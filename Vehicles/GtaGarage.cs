using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading;

namespace Arise_RTM
{
    /// <summary>
    /// Reads the live vehicle pool and edits vehicles through the game's own natives.
    ///
    /// The pool is enumerated through memory (read-only) so a scan is quick and does not need any
    /// native handler. Vehicles are converted to script handles with the game's entity-handle
    /// helper, and every edit is then made with the normal vehicle natives (the same calls the
    /// scripts use), so no undocumented structure is overwritten.
    ///
    /// Garage association is by zone: when a garage interior is loaded its vehicles sit around the
    /// interior placement in garages.txt. Property names are not exposed by the game in a readable
    /// form, so the zones are labelled by garage type.
    /// </summary>
    public sealed class GtaGarage
    {
        // ---- game 1.57 addresses ------------------------------------------------------
        // Offsets are image-relative (the dump's "va" column, image base 0x400000).

        private const ulong VehiclePoolRoot = 0x3A488B0;   // vehicle.pool: root -> manager -> pool
        private const ulong PlayerFactoryRoot = 0x3678708; // player.factory -> local ped at +0x8

        // The entity pool that every entity native uses. The pointer at this address is the pool
        // object; the pool's own layout is base @0x0, flags @0x8, count @0x10, stride @0x14.
        private const ulong EntityPoolRoot = 0x42B2BE0;

        private const int PoolBase = 0x0;                  // qword: entry array
        private const int PoolCount = 0x8;                 // u32: entry count
        private const int PoolStride = 0x18;               // bytes per entry
        private const int PoolItem = 0x0;                  // qword: entity pointer

        private const int EntityBlockStart = 0x20;         // read from entity + 0x20
        private const int EntityBlockLength = 0x88;        // covers up to position + 0x90 + 12
        private const int EntityModelInfoAt = 0x00;        // entity + 0x20
        private const int EntityTypeAt = 0x08;             // entity + 0x28
        private const int EntityPositionAt = 0x70;         // entity + 0x90
        private const int VehicleType = 3;                 // raw entity type byte at entity + 0x28

        // GET_ENTITY_TYPE maps the raw type to 1 = ped, 2 = vehicle, 3 = object.
        private const int NativeVehicleType = 2;

        private const int EntityPoolBase = 0x0;            // qword: entry array
        private const int EntityPoolFlags = 0x8;           // qword: one flag/generation byte per slot
        private const int EntityPoolCount = 0x10;          // u32: slot count
        private const int EntityPoolStride = 0x14;         // u32: bytes per slot
        private const int EntityPoolItem = 0x8;            // qword: entity pointer inside a slot

        private const int PoolMax = 20000;
        private const int WorldMax = 2000;

        // When the player is standing in a garage interior, every car in there is close to the
        // player. These limits are used as a fallback for garages whose interior coordinates are
        // not in garages.txt (the game uses a different placement for every property).
        private const float InteriorRadius = 90f;
        private const float InteriorHeight = 70f;

        // The "current garage" view is deliberately wider than the grouping radius so cars at the
        // far end of a large garage (arena, hangar) are still listed.
        private const float CurrentGarageRadius = 150f;
        private const float CurrentGarageHeight = 100f;

        // Cars created next to the player are spread over a ring instead of all taking the same
        // spot: a pile of vehicles in one place pushes into the player, explodes and froze the
        // console after the seventh spawn of a pack.
        private const int SpawnRing = 8;
        private const float SpawnRadius = 9f;
        private const float SpawnSpacing = 5f;

        private const int ScratchOut = 0x300;
        private const int ScratchString = 0x400;
        private const int ScratchHandle = 0x500;
        // GET_ALL_VEHICLES output: qword capacity followed by one qword handle per vehicle.
        private const int ScratchPool = 0x1000;
        private const int PoolNativeCapacity = 256;

        private readonly StatEngine engine;
        private readonly Action<string> log;
        private readonly SavedGarageStore saved;
        private readonly HashSet<int> reportedStaleHandles = new HashSet<int>();

        public GtaGarage(StatEngine engine, Action<string> log)
        {
            this.engine = engine;
            this.log = log;
            saved = new SavedGarageStore(engine, log);
        }

        /// <summary>The game's own saved-garage lists (personal vehicles and garage slots).</summary>
        public SavedGarageStore Saved
        {
            get { return saved; }
        }

        /// <summary>Locates the saved-garage structures; read-only and safe to call from a worker.</summary>
        public bool LocateSaved()
        {
            return saved.Locate();
        }

        // ---- scan ----------------------------------------------------------------------

        /// <summary>Reads the vehicle pool, resolves model names and groups the vehicles by garage zone.</summary>
        public GarageScan Scan(IList<GarageZone> zones, Action<int, int> progress)
        {
            GarageScan scan = new GarageScan();
            if (zones == null)
                zones = new List<GarageZone>();

            foreach (GarageZone zone in zones)
            {
                if (zone != null && !zone.IsWorld)
                    scan.ByZone[zone.Key] = new List<VehicleEntity>();
            }

            // Work out the garage the player is standing in before grouping the vehicles. Most
            // online garages are interiors below the map, and every property has its own
            // placement, so the fixed centres in garages.txt do not always cover the one the
            // player owns. In that case the cars are grouped around the player instead.
            float px = 0f, py = 0f, pz = 0f;
            bool playerKnown = TryReadPlayerPosition(out px, out py, out pz);
            GarageZone current = null;
            bool interior = false;
            if (playerKnown)
            {
                current = GarageCatalog.ZoneAt(px, py, pz);
                if (current != null)
                {
                    interior = true;
                }
                else if (pz < -20f)
                {
                    // Below the map means an interior even when its centre is not in the list.
                    interior = true;
                    current = NearestZone(zones, px, py, pz, 500f);
                    if (current == null)
                    {
                        current = new GarageZone
                        {
                            Key = "current_garage",
                            Name = "Current garage",
                            Kind = "online",
                            X = px,
                            Y = py,
                            Z = pz,
                            Radius = InteriorRadius,
                            Capacity = 0
                        };
                    }
                }
            }

            Dictionary<ulong, VehicleEntity> found = new Dictionary<ulong, VehicleEntity>();
            int poolCount;
            if (!ReadPool(found, progress, out poolCount, false))
                return scan;

            scan.PoolEntries = poolCount;

            // A car that is still streaming in can be missing its position during the first pass,
            // which made Read garage miss cars in garages that had just opened. While the player
            // is inside an interior, read the pool a second time after a short pause and merge the
            // two results. Cars that have spawned since are added; known cars stay even if they
            // momentarily dropped out of the pool.
            if (interior)
            {
                Thread.Sleep(500);
                Dictionary<ulong, VehicleEntity> again = new Dictionary<ulong, VehicleEntity>();
                int ignored;
                if (ReadPool(again, null, out ignored, true))
                {
                    int added = 0;
                    foreach (KeyValuePair<ulong, VehicleEntity> pair in again)
                    {
                        VehicleEntity existing;
                        if (!found.TryGetValue(pair.Key, out existing))
                        {
                            found[pair.Key] = pair.Value;
                            added++;
                            continue;
                        }

                        // Refresh the position/model of cars that were already known.
                        existing.X = pair.Value.X;
                        existing.Y = pair.Value.Y;
                        existing.Z = pair.Value.Z;
                        if (existing.ModelHash == 0)
                        {
                            existing.ModelHash = pair.Value.ModelHash;
                            existing.Model = pair.Value.Model;
                            existing.Display = pair.Value.Display;
                            existing.ClassName = pair.Value.ClassName;
                        }
                    }

                    if (added > 0)
                        log($"Vehicle pool: second pass found {added} more vehicle(s) while inside an interior.");
                }
            }

            scan.Vehicles.AddRange(found.Values);
            scan.Vehicles.Sort((a, b) => a.Address.CompareTo(b.Address));

            AssignZones(scan, zones, current, interior, px, py, pz);

            // Always build the virtual "Saved garage cars" zone from the game's saved data. It
            // does not depend on the live pool or on interior detection, so it is the stable
            // view to use when a garage scan comes back empty.
            try
            {
                AddSavedVehicles(scan);
            }
            catch (Exception ex)
            {
                log("Garage: could not read the saved garage list: " + ex.Message);
            }

            // While an apartment or garage interior is loaded, its cars often are not in the live
            // vehicle pool at all (the game keeps them dormant in the saved personal-vehicle data).
            // Add those saved cars to the current garage so Read garage never shows it empty.
            if (interior && current != null)
            {
                try
                {
                    AddStoredVehicles(scan, current);
                }
                catch (Exception ex)
                {
                    log("Garage: could not read the saved garage vehicles: " + ex.Message);
                }
            }

            AddVirtualZones(scan, current, interior, px, py, pz);

            DetectGarages(scan, current, interior);

            // Actionable diagnostics: when a garage still looks empty, show where the live cars
            // actually are instead of only saying that none were found.
            if (interior && current != null)
            {
                List<VehicleEntity> here = scan.ForZone(current);
                int near = 0;
                foreach (VehicleEntity vehicle in scan.Vehicles)
                {
                    float dx = vehicle.X - px, dy = vehicle.Y - py;
                    if (dx * dx + dy * dy <= InteriorRadius * InteriorRadius &&
                        Math.Abs(vehicle.Z - pz) <= InteriorHeight)
                        near++;
                }

                log($"Garage: {here.Count} vehicle(s) grouped in {current.Name}; {near} live vehicle(s) " +
                    $"within {InteriorRadius:0} m of the player.");

                if (here.Count == 0 && scan.Vehicles.Count > 0)
                {
                    List<VehicleEntity> nearest = new List<VehicleEntity>(scan.Vehicles);
                    nearest.Sort((a, b) =>
                        DistanceXZ(a, px, py).CompareTo(DistanceXZ(b, px, py)));

                    StringBuilder lines = new StringBuilder();
                    for (int i = 0; i < nearest.Count && i < 5; i++)
                    {
                        VehicleEntity vehicle = nearest[i];
                        if (i > 0)
                            lines.Append("; ");
                        lines.Append($"{vehicle.Title} at {vehicle.X:0.0}, {vehicle.Y:0.0}, {vehicle.Z:0.0} " +
                                     $"({DistanceXZ(vehicle, px, py):0} m)");
                    }

                    log("Garage: no cars were grouped around the player. If you are in the apartment/property " +
                        "rather than the garage itself, walk into the garage and press Read garage again. " +
                        "Nearest live vehicles: " + lines + ".");
                }
            }

            progress?.Invoke(poolCount, poolCount);
            int storedCount = scan.ByZone.Values.Sum(list => list.Count(v => v.Stored));
            log($"Vehicle pool: {scan.PoolEntries} entries, {scan.Vehicles.Count} live vehicles, " +
                $"{scan.ZoneVehicleCount} in {scan.ByZone.Count(z => z.Value.Count > 0 && !GarageZone.IsVirtualKey(z.Key) && !GarageZone.IsPropertyKey(z.Key))} detected garages, " +
                $"{scan.World.Count} elsewhere" +
                (storedCount > 0 ? $", {storedCount} stored from the game's saved garage data." : "."));

            List<string> detected = zones
                .Where(zone => zone != null && !zone.IsWorld && scan.ForZone(zone).Count > 0)
                .Select(zone => zone.Name)
                .ToList();
            if (detected.Count > 0)
                log("Owned garages detected in this scan: " + string.Join(", ", detected) + ".");
            if (scan.CurrentZone != null)
                log("Player is inside: " + scan.CurrentZone.Name +
                    (playerKnown ? $" at {px:0.0}, {py:0.0}, {pz:0.0}." : "."));

            return scan;
        }

        /// <summary>
        /// Marks the garages that actually hold vehicles as owned/detected, and remembers them so the
        /// list no longer shows every garage that exists in the game.
        /// </summary>
        private void DetectGarages(GarageScan scan, GarageZone current, bool interior)
        {
            foreach (KeyValuePair<string, List<VehicleEntity>> pair in scan.ByZone)
            {
                if (pair.Value.Count > 0 && !string.Equals(pair.Key, "current_garage", StringComparison.OrdinalIgnoreCase) &&
                    !GarageZone.IsVirtualKey(pair.Key))
                    GarageCatalog.MarkDetected(pair.Key);
            }

            scan.CurrentZone = current;
            if (current != null && !string.Equals(current.Key, "current_garage", StringComparison.OrdinalIgnoreCase))
                GarageCatalog.MarkDetected(current.Key);

            if (interior && current != null)
                log($"Garage: player is in {current.Name} at {current.X:0.0}, {current.Y:0.0}, {current.Z:0.0}.");
        }

        /// <summary>Nearest garage zone by 3D distance, ignoring its radius (used for interiors that moved).</summary>
        private static GarageZone NearestZone(IList<GarageZone> zones, float x, float y, float z, float maximum)
        {
            GarageZone best = null;
            float bestDistance = maximum;

            foreach (GarageZone zone in zones)
            {
                if (zone == null || zone.IsWorld)
                    continue;

                float distance = zone.DistanceTo(x, y, z);
                if (distance < bestDistance)
                {
                    best = zone;
                    bestDistance = distance;
                }
            }

            return best;
        }

        private static float DistanceXZ(VehicleEntity vehicle, float x, float y)
        {
            float dx = vehicle.X - x, dy = vehicle.Y - y;
            return (float)Math.Sqrt(dx * dx + dy * dy);
        }

        /// <summary>
        /// Reads the live vehicle pool into <paramref name="into"/>, keyed by entity address.
        /// Returns false (after logging, unless quiet) when the pool layout cannot be read.
        /// </summary>
        private bool ReadPool(Dictionary<ulong, VehicleEntity> into, Action<int, int> progress,
            out int count, bool quiet)
        {
            count = 0;

            // PS5 1.11: the old vehicle.pool memory anchors are gone, so ask the game's own
            // GET_ALL_VEHICLES native for the live pool. Each handle is validated and its
            // model/position read through natives instead of touching unknown pool layouts.
            if (engine.IsPs5)
                return ReadPoolNative(into, progress, out count, quiet);

            ulong root = engine.GlobalAddress(VehiclePoolRoot);
            ulong manager = ReadQword(root);
            if (!LooksLikePointer(manager))
            {
                if (!quiet)
                    log("Vehicle pool: the manager pointer is not readable (is the game in a session?).");
                return false;
            }

            ulong pool = ReadQword(manager + PoolBase);
            if (!LooksLikePointer(pool))
            {
                if (!quiet)
                    log("Vehicle pool: the pool pointer is not readable.");
                return false;
            }

            uint entries = ReadUInt32(pool + PoolCount);
            if (entries > PoolMax)
            {
                ushort shortCount = ReadUInt16(pool + PoolCount);
                if (shortCount > 0)
                    entries = shortCount;
            }

            if (entries == 0 || entries > PoolMax)
            {
                if (!quiet)
                    log($"Vehicle pool: unexpected entry count {entries}.");
                return false;
            }

            ulong array = ReadQword(pool + PoolBase);
            if (!LooksLikePointer(array))
            {
                if (!quiet)
                    log("Vehicle pool: the entry array is not readable.");
                return false;
            }

            byte[] slots = engine.ReadGameMemory(array, (int)entries * PoolStride);
            if (slots == null || slots.Length < (int)entries * PoolStride)
            {
                if (!quiet)
                    log("Vehicle pool: could not read the entry array.");
                return false;
            }

            count = (int)entries;
            for (int i = 0; i < entries; i++)
            {
                ulong entity = BitConverter.ToUInt64(slots, i * PoolStride + PoolItem);
                if (!LooksLikePointer(entity))
                    continue;

                byte[] block = engine.ReadGameMemory(entity + EntityBlockStart, EntityBlockLength);
                if (block == null || block.Length < EntityBlockLength)
                    continue;

                if (block[EntityTypeAt] != VehicleType)
                    continue;

                float x = BitConverter.ToSingle(block, EntityPositionAt);
                float y = BitConverter.ToSingle(block, EntityPositionAt + 4);
                float z = BitConverter.ToSingle(block, EntityPositionAt + 8);

                // A zero position usually means the entity has not streamed in yet. Skip it in
                // this pass; the second interior pass will pick it up once it has a position.
                if (float.IsNaN(x) || float.IsNaN(y) || float.IsNaN(z) || (x == 0f && y == 0f && z == 0f))
                    continue;

                ulong modelInfo = BitConverter.ToUInt64(block, EntityModelInfoAt);
                uint hash = SniffModelHash(modelInfo);

                VehicleInfo info = null;
                if (hash != 0)
                    VehicleCatalog.TryGetHash(hash, out info);

                into[entity] = new VehicleEntity
                {
                    Address = entity,
                    ModelHash = hash,
                    Model = info != null ? info.Model : string.Empty,
                    Display = info != null ? info.Display : string.Empty,
                    ClassName = info != null ? info.ClassName : string.Empty,
                    X = x,
                    Y = y,
                    Z = z
                };

                if (i % 10 == 0)
                    progress?.Invoke(i, count);
            }

            return true;
        }

        /// <summary>
        /// PS5 enumeration through GET_ALL_VEHICLES: the native fills a capacity qword followed by
        /// one qword script handle per live vehicle. Every handle is validated and its model and
        /// position are read with natives; Address stays 0 so ResolveHandle uses the handle path.
        /// </summary>
        private bool ReadPoolNative(Dictionary<ulong, VehicleEntity> into, Action<int, int> progress,
            out int count, bool quiet)
        {
            count = 0;
            if (!engine.IsAvailable(VehicleNatives.GetAllVehicles))
            {
                if (!quiet)
                    log("Vehicle pool: GET_ALL_VEHICLES is unavailable on this build.");
                return false;
            }

            try
            {
                byte[] input = new byte[(PoolNativeCapacity + 1) * 8];
                Buffer.BlockCopy(BitConverter.GetBytes((ulong)PoolNativeCapacity), 0, input, 0, 8);
                engine.WriteScratch(ScratchPool, input);
                ulong address = engine.NativeScratch(ScratchPool);
                ulong returned = engine.Call(VehicleNatives.GetAllVehicles, address);
                if (returned == 0)
                    return true;
                if (returned > (ulong)PoolNativeCapacity)
                {
                    if (!quiet)
                        log($"Vehicle pool: GET_ALL_VEHICLES reported {returned} vehicles; the {PoolNativeCapacity}-entry buffer is too small, scan refused.");
                    return false;
                }

                int handles = (int)returned;
                int bytes = (handles + 1) * 8;
                byte[] buffer = engine.ReadGameMemory(address, bytes);
                if (buffer == null || buffer.Length < bytes)
                {
                    if (!quiet)
                        log("Vehicle pool: could not read the GET_ALL_VEHICLES output.");
                    return false;
                }

                // PS5: one game-thread batch asks for every handle's coords and model together.
                if (engine.IsPs5 && handles > 0 &&
                    engine.IsAvailable(VehicleNatives.GetEntityCoords) && engine.IsAvailable(VehicleNatives.GetModel) &&
                    TryReadPoolNativeBatch(buffer, handles, into, progress))
                {
                    count = handles;
                    return true;
                }

                for (int i = 0; i < handles; i++)
                {
                    // GET_ALL_VEHICLES only returns live vehicle handles; GET_ENTITY_COORDS and
                    // GET_ENTITY_MODEL validate internally, so two calls per car instead of four.
                    int handle = unchecked((int)(uint)BitConverter.ToUInt64(buffer, (i + 1) * 8));
                    if (handle == 0)
                        continue;

                    float x, y, z;
                    if (!engine.TryCallVec3(VehicleNatives.GetEntityCoords, out x, out y, out z, U(handle), 1))
                        continue;
                    if (float.IsNaN(x) || float.IsNaN(y) || float.IsNaN(z) ||
                        (x == 0f && y == 0f && z == 0f))
                        continue;

                    uint modelHash = unchecked((uint)engine.Call(VehicleNatives.GetModel, U(handle)));
                    if (modelHash == 0)
                        continue;
                    VehicleInfo info = null;
                    if (modelHash != 0)
                        VehicleCatalog.TryGetHash(modelHash, out info);

                    into[(ulong)(uint)handle] = new VehicleEntity
                    {
                        Address = 0,
                        Handle = handle,
                        ModelHash = modelHash,
                        Model = info != null ? info.Model : string.Empty,
                        Display = info != null ? info.Display : string.Empty,
                        ClassName = info != null ? info.ClassName : string.Empty,
                        X = x,
                        Y = y,
                        Z = z
                    };

                    if (i % 10 == 0)
                        progress?.Invoke(i, handles);
                }

                count = handles;
                return true;
            }
            catch (Exception ex)
            {
                if (!quiet)
                    log("Vehicle pool: GET_ALL_VEHICLES scan failed: " + ex.Message);
                return false;
            }
        }

        /// <summary>
        /// PS5 batched vehicle scan: GET_ENTITY_COORDS + GET_ENTITY_MODEL for up to 128 handles per
        /// lane job. Returns false when a batch is refused so the caller runs the single-call path.
        /// </summary>
        private bool TryReadPoolNativeBatch(byte[] buffer, int handles, Dictionary<ulong, VehicleEntity> into,
            Action<int, int> progress)
        {
            const int handlesPerBatch = StatEngine.NativeBatchMax / 2;
            List<int> live = new List<int>();
            List<int> positions = new List<int>();
            for (int i = 0; i < handles; i++)
            {
                int handle = unchecked((int)(uint)BitConverter.ToUInt64(buffer, (i + 1) * 8));
                if (handle == 0)
                    continue;
                live.Add(handle);
                positions.Add(i);
            }

            for (int start = 0; start < live.Count; start += handlesPerBatch)
            {
                int take = Math.Min(handlesPerBatch, live.Count - start);
                List<StatEngine.NativeBatchRead> calls = new List<StatEngine.NativeBatchRead>(take * 2);
                for (int k = 0; k < take; k++)
                {
                    ulong handle = U(live[start + k]);
                    calls.Add(new StatEngine.NativeBatchRead(VehicleNatives.GetEntityCoords, 2, handle, 1UL));
                    calls.Add(new StatEngine.NativeBatchRead(VehicleNatives.GetModel, 1, handle));
                }

                byte[][] results;
                if (!engine.TryReadNativeBatch(calls, out results))
                    return false;

                for (int k = 0; k < take; k++)
                {
                    byte[] raw = results[k * 2];
                    float x = BitConverter.ToSingle(raw, 0);
                    float y = BitConverter.ToSingle(raw, 8);
                    float z = BitConverter.ToSingle(raw, 16);
                    if (float.IsNaN(x) || float.IsNaN(y) || float.IsNaN(z) ||
                        float.IsInfinity(x) || float.IsInfinity(y) || float.IsInfinity(z) ||
                        (x == 0f && y == 0f && z == 0f))
                        continue;

                    uint modelHash = unchecked((uint)BitConverter.ToUInt64(results[k * 2 + 1], 0));
                    if (modelHash == 0)
                        continue;

                    VehicleInfo info = null;
                    VehicleCatalog.TryGetHash(modelHash, out info);
                    int handle = live[start + k];
                    into[(ulong)(uint)handle] = new VehicleEntity
                    {
                        Address = 0,
                        Handle = handle,
                        ModelHash = modelHash,
                        Model = info != null ? info.Model : string.Empty,
                        Display = info != null ? info.Display : string.Empty,
                        ClassName = info != null ? info.ClassName : string.Empty,
                        X = x,
                        Y = y,
                        Z = z
                    };

                    int position = positions[start + k];
                    if (position % 10 == 0)
                        progress?.Invoke(position, handles);
                }
            }
            return true;
        }

        private static void AssignZones(GarageScan scan, IList<GarageZone> zones, GarageZone current,
            bool interior, float px, float py, float pz)
        {
            // 1. Normal match against the garage centres in garages.txt.
            foreach (VehicleEntity vehicle in scan.Vehicles)
            {
                GarageZone best = null;
                float bestDistance = float.MaxValue;

                foreach (GarageZone zone in zones)
                {
                    if (zone == null || zone.IsWorld)
                        continue;

                    float distance = zone.DistanceTo(vehicle.X, vehicle.Y, vehicle.Z);
                    if (distance <= zone.Radius && distance < bestDistance)
                    {
                        best = zone;
                        bestDistance = distance;
                    }
                }

                vehicle.Zone = best;
                vehicle.Distance = best == null ? 0f : bestDistance;
            }

            // 2. While inside a garage interior, take every car around the player, including cars
            //    that a fixed zone in garages.txt claimed. Apartment garages share one part of the
            //    map and their radii overlap, so a car in the open garage could otherwise be filed
            //    under a neighbouring apartment and the open garage would look empty.
            if (interior && current != null)
            {
                float radius = Math.Max(current.Radius, InteriorRadius);
                foreach (VehicleEntity vehicle in scan.Vehicles)
                {
                    float dx = vehicle.X - px;
                    float dy = vehicle.Y - py;
                    if (dx * dx + dy * dy > radius * radius)
                        continue;
                    if (Math.Abs(vehicle.Z - pz) > InteriorHeight)
                        continue;

                    vehicle.Zone = current;
                    vehicle.Distance = (float)Math.Sqrt(dx * dx + dy * dy);
                }
            }

            // 3. Build the per-garage lists from scratch.
            foreach (KeyValuePair<string, List<VehicleEntity>> pair in scan.ByZone)
                pair.Value.Clear();
            scan.World.Clear();

            Dictionary<string, GarageZone> byKey = new Dictionary<string, GarageZone>(StringComparer.OrdinalIgnoreCase);
            foreach (GarageZone zone in zones)
            {
                if (zone != null && !zone.IsWorld)
                    byKey[zone.Key] = zone;
            }
            if (current != null && !current.IsWorld)
                byKey[current.Key] = current;

            foreach (VehicleEntity vehicle in scan.Vehicles)
            {
                if (vehicle.Zone == null)
                {
                    scan.World.Add(vehicle);
                    continue;
                }

                List<VehicleEntity> list;
                if (!scan.ByZone.TryGetValue(vehicle.Zone.Key, out list))
                {
                    list = new List<VehicleEntity>();
                    scan.ByZone[vehicle.Zone.Key] = list;
                }

                list.Add(vehicle);
            }

            // 4. Sort every garage. The current interior is never trimmed by capacity: it is the
            //    list the user is looking at, and dropping cars there is worse than showing a few
            //    extra ones after a bad capacity entry. Other zones keep their capacity.
            foreach (KeyValuePair<string, List<VehicleEntity>> pair in scan.ByZone)
            {
                pair.Value.Sort((a, b) => a.Distance.CompareTo(b.Distance));

                GarageZone zone;
                if (!byKey.TryGetValue(pair.Key, out zone) || zone == null)
                    continue;

                bool isCurrent = interior && current != null &&
                                 string.Equals(current.Key, zone.Key, StringComparison.OrdinalIgnoreCase);
                if (isCurrent || zone.Capacity <= 0 || pair.Value.Count <= zone.Capacity)
                    continue;

                for (int i = zone.Capacity; i < pair.Value.Count; i++)
                {
                    VehicleEntity extra = pair.Value[i];
                    extra.Zone = null;
                    extra.Distance = 0f;
                    scan.World.Add(extra);
                }

                pair.Value.RemoveRange(zone.Capacity, pair.Value.Count - zone.Capacity);
            }

            scan.World.Sort((a, b) => string.Compare(a.Title, b.Title, StringComparison.OrdinalIgnoreCase));
            if (scan.World.Count > WorldMax)
                scan.World.RemoveRange(WorldMax, scan.World.Count - WorldMax);
        }

        /// <summary>
        /// Adds every car the game has saved in a garage to a virtual zone that never depends on
        /// the live pool or on the player's position. This is the stable view to pick when a garage
        /// scan looks empty, and it also exports cars that are not spawned.
        /// </summary>
        private void AddSavedVehicles(GarageScan scan)
        {
            scan.SavedZone = null;

            // MpsvReady is enough: the personal-vehicle entries can be read and written even when
            // the garage-slot array could not be confirmed in this game state.
            if (!saved.MpsvReady)
                return;

            List<SavedVehicle> all = saved.ReadVehicles();
            List<SavedVehicle> vehicles = all
                .Where(v => v.PropertyIndex >= 0)
                .ToList();

            // The garage-slot array moves when the game changes state (loading, entering an
            // interior, a session change), and a scan that cannot confirm it used to leave the
            // whole "Saved garage cars" view empty. The personal-vehicle entries themselves are
            // still valid, so fall back to listing every one of them instead of showing nothing.
            if (vehicles.Count == 0 && all.Count > 0)
            {
                vehicles = all;
                log("Garage: the garage slots are not confirmed in this game state; listing every " +
                    "personal vehicle from the saved garage data instead.");
            }

            if (vehicles.Count == 0)
                return;

            GarageZone zone = new GarageZone
            {
                Key = GarageZone.SavedKey,
                Name = "Saved garage cars",
                Kind = "saved",
                Radius = 0f,
                Capacity = 0
            };

            List<VehicleEntity> list = vehicles
                .Select(v => CreateStoredVehicle(v, zone))
                .OrderBy(v => v.Garage, StringComparer.OrdinalIgnoreCase)
                .ThenBy(v => v.Slot)
                .ThenBy(v => v.Title, StringComparer.OrdinalIgnoreCase)
                .ToList();

            scan.ByZone[zone.Key] = list;
            scan.SavedZone = zone;
            log($"Garage: {list.Count} parked car(s) from the game's saved garage data are listed " +
                "under 'Saved garage cars'.");

            // One entry per property too, so every garage the player owns can be selected by name
            // even when its interior position is unknown (the game does not expose property names
            // or interior placements). These entries never depend on the live vehicle pool.
            List<GarageProperty> properties = saved.SnapshotProperties();
            Dictionary<int, GarageProperty> byIndex = new Dictionary<int, GarageProperty>();
            foreach (GarageProperty property in properties)
                byIndex[property.Index] = property;

            foreach (IGrouping<int, SavedVehicle> group in vehicles.GroupBy(v => v.PropertyIndex))
            {
                GarageProperty property;
                if (!byIndex.TryGetValue(group.Key, out property))
                    continue;

                GarageZone propertyZone = GarageZone.ForProperty(property);
                if (propertyZone == null)
                    continue;

                List<VehicleEntity> stored = group
                    .OrderBy(v => v.Slot)
                    .ThenBy(v => v.Title, StringComparer.OrdinalIgnoreCase)
                    .Select(v => CreateStoredVehicle(v, propertyZone))
                    .ToList();

                scan.ByZone[propertyZone.Key] = stored;
            }

            log($"Garage: {scan.ByZone.Keys.Count(GarageZone.IsPropertyKey)} owned garage(s) from the " +
                "game's saved garage list are selectable by name.");
        }

        /// <summary>A display entry for a car that exists only in the saved garage data.</summary>
        private VehicleEntity CreateStoredVehicle(SavedVehicle storedVehicle, GarageZone zone)
        {
            string display = storedVehicle.Display;
            if (string.IsNullOrWhiteSpace(display))
                display = !string.IsNullOrWhiteSpace(storedVehicle.Model)
                    ? storedVehicle.Model
                    : "Vehicle 0x" + storedVehicle.ModelHash.ToString("X8");

            return new VehicleEntity
            {
                Stored = true,
                SavedId = storedVehicle.Id,
                ModelHash = storedVehicle.ModelHash,
                Model = storedVehicle.Model,
                Display = display,
                ClassName = "stored",
                Plate = storedVehicle.Plate,
                Garage = storedVehicle.Garage,
                Slot = storedVehicle.Slot,
                Zone = zone,
                Distance = 0f,
                Settings = saved.ReadSettings(storedVehicle)
            };
        }

        /// <summary>
        /// Builds the two location-independent views:
        ///  - "All live cars (world)": every live vehicle in the pool, even when it was matched to
        ///    a garage zone, so the world list is not limited to the few cars outside garages.
        ///  - "Current garage (all live cars)": every live vehicle around the player inside the
        ///    interior, regardless of who owns it. This also works in another player's garage.
        /// </summary>
        private void AddVirtualZones(GarageScan scan, GarageZone current, bool interior,
            float px, float py, float pz)
        {
            GarageZone all = new GarageZone
            {
                Key = GarageZone.AllLiveKey,
                Name = "All live cars (world)",
                Kind = "world",
                Radius = 0f,
                Capacity = 0
            };

            List<VehicleEntity> live = new List<VehicleEntity>();
            foreach (VehicleEntity vehicle in scan.Vehicles)
            {
                if (vehicle == null || vehicle.Stored)
                    continue;

                vehicle.PlayerDistance = DistanceTo(vehicle, px, py, pz);
                live.Add(vehicle);
            }

            live.Sort((a, b) => a.PlayerDistance.CompareTo(b.PlayerDistance));
            scan.ByZone[all.Key] = live;
            scan.AllLiveZone = all;
            log($"Garage: {live.Count} live car(s) listed under '{all.Name}'.");

            if (!interior || current == null)
                return;

            GarageZone here = new GarageZone
            {
                Key = GarageZone.CurrentAllKey,
                Name = "Current garage (all live cars)",
                Kind = "interior",
                X = px,
                Y = py,
                Z = pz,
                Radius = CurrentGarageRadius,
                Capacity = 0
            };

            List<VehicleEntity> inside = new List<VehicleEntity>();
            foreach (VehicleEntity vehicle in scan.Vehicles)
            {
                if (vehicle == null || vehicle.Stored)
                    continue;

                float dx = vehicle.X - px, dy = vehicle.Y - py;
                if (dx * dx + dy * dy > CurrentGarageRadius * CurrentGarageRadius)
                    continue;
                if (Math.Abs(vehicle.Z - pz) > CurrentGarageHeight)
                    continue;

                vehicle.PlayerDistance = DistanceTo(vehicle, px, py, pz);
                inside.Add(vehicle);
            }

            inside.Sort((a, b) => a.PlayerDistance.CompareTo(b.PlayerDistance));
            scan.ByZone[here.Key] = inside;
            scan.CurrentAllZone = here;
            log($"Garage: {inside.Count} live car(s) listed under 'Current garage (all live cars)' " +
                $"within {CurrentGarageRadius:0} m.");
        }

        private static float DistanceTo(VehicleEntity vehicle, float x, float y, float z)
        {
            float dx = vehicle.X - x, dy = vehicle.Y - y, dz = vehicle.Z - z;
            return (float)Math.Sqrt(dx * dx + dy * dy + dz * dz);
        }

        /// <summary>
        /// Adds the cars the game has stored for the garage the player is standing in. The live
        /// vehicle pool is empty inside many apartment garages, so the saved personal-vehicle data
        /// is the only complete source there. Cars that are already in the live list are not added
        /// twice; the match is by model hash because the scan does not read plates (too slow).
        /// </summary>
        private void AddStoredVehicles(GarageScan scan, GarageZone current)
        {
            if (!saved.Ready)
                return;

            List<GarageProperty> owners = saved.PropertiesForZone(current.Name, current.Key, current.Capacity);
            if (owners.Count == 0)
            {
                log($"Garage: no saved garage matches '{current.Name}'; saved cars were not added.");
                return;
            }

            HashSet<int> wanted = new HashSet<int>(owners.Select(p => p.Index));
            List<SavedVehicle> stored = saved.ReadVehicles()
                .Where(v => v.PropertyIndex >= 0 && wanted.Contains(v.PropertyIndex))
                .ToList();

            if (stored.Count == 0)
            {
                log($"Garage: saved garage(s) {string.Join(", ", owners.Select(p => p.Name))} " +
                    "hold no cars.");
                return;
            }

            List<VehicleEntity> here;
            if (!scan.ByZone.TryGetValue(current.Key, out here))
            {
                here = new List<VehicleEntity>();
                scan.ByZone[current.Key] = here;
            }

            // Count the live cars per model. A live Blista covers one stored Blista, so a garage
            // with two of them still lists the second one as stored.
            Dictionary<uint, int> live = new Dictionary<uint, int>();
            foreach (VehicleEntity vehicle in here)
            {
                if (vehicle.ModelHash == 0)
                    continue;

                int count;
                live.TryGetValue(vehicle.ModelHash, out count);
                live[vehicle.ModelHash] = count + 1;
            }

            int added = 0;
            int duplicate = 0;
            foreach (SavedVehicle storedVehicle in stored)
            {
                int count;
                if (storedVehicle.ModelHash != 0 &&
                    live.TryGetValue(storedVehicle.ModelHash, out count) && count > 0)
                {
                    live[storedVehicle.ModelHash] = count - 1;
                    duplicate++;
                    continue;
                }

                here.Add(CreateStoredVehicle(storedVehicle, current));
                added++;
            }

            log($"Garage: added {added} saved vehicle(s) to {current.Name} from " +
                string.Join(", ", owners.Select(p => p.Name)) +
                (duplicate > 0 ? $"; {duplicate} already live." : "."));
        }

        /// <summary>Finds a known vehicle hash in the model-info block (the hash offset is not part of the dump).</summary>
        private uint SniffModelHash(ulong modelInfo)
        {
            if (!LooksLikePointer(modelInfo))
                return 0;

            byte[] data = engine.ReadGameMemory(modelInfo, 0x60);
            if (data == null)
                return 0;

            for (int offset = 0x08; offset + 4 <= data.Length; offset += 4)
            {
                uint hash = BitConverter.ToUInt32(data, offset);
                if (hash == 0)
                    continue;

                VehicleInfo info;
                if (VehicleCatalog.TryGetHash(hash, out info))
                    return hash;
            }

            return 0;
        }

        // ---- handle resolution ---------------------------------------------------------

        /// <summary>Resolves the script handle (the value vehicle natives expect) for a pool entity.</summary>
        public int ResolveHandle(VehicleEntity vehicle)
        {
            if (vehicle == null)
                return 0;

            // A freshly created car carries the script handle CREATE_VEHICLE returned but has no
            // entity-pool address yet. Validate it with the game's own natives and accept it when
            // the entity exists and is a vehicle, so edits and delete work on newly spawned cars.
            if (vehicle.Address == 0)
            {
                if (vehicle.Handle == 0)
                    return 0;
                if (HandleIsVehicle(vehicle.Handle, 0, true))
                    return vehicle.Handle;

                if (reportedStaleHandles.Add(vehicle.Handle))
                    log($"Handle {vehicle.Handle} is no longer a live vehicle; it may have been deleted. Read the garage again.");
                return 0;
            }

            if (vehicle.Handle != 0 && HandleIsVehicle(vehicle.Handle, vehicle.Address))
                return vehicle.Handle;

            vehicle.Handle = 0;
            int handle = ResolveHandleFromPool(vehicle.Address);
            if (handle == 0)
            {
                log($"No entity-pool slot matched entity 0x{vehicle.Address:X}; it may have despawned. Read the garage again.");
                return 0;
            }

            if (!HandleIsVehicle(handle, vehicle.Address))
                return 0;

            vehicle.Handle = handle;
            log($"Vehicle {vehicle.Title}: entity 0x{vehicle.Address:X} -> handle {handle} (slot {handle >> 8}).");
            return handle;
        }

        /// <summary>
        /// Builds the script handle from the entity pool exactly the way the game's own resolver does
        /// (entity_pool, VA 0x22E5180): index = handle &gt;&gt; 8, low byte = flags[index].
        /// This is read-only and cannot execute a wrong address, unlike calling an internal helper.
        /// </summary>
        private int ResolveHandleFromPool(ulong entity)
        {
            if (!LooksLikePointer(entity))
                return 0;

            try
            {
                ulong pool = ReadQword(engine.GlobalAddress(EntityPoolRoot));
                if (!LooksLikePointer(pool))
                {
                    log("Entity pool: the pool pointer is not readable.");
                    return 0;
                }

                ulong array = ReadQword(pool + EntityPoolBase);
                ulong flags = ReadQword(pool + EntityPoolFlags);
                uint count = ReadUInt32(pool + EntityPoolCount);
                uint stride = ReadUInt32(pool + EntityPoolStride);

                if (!LooksLikePointer(array) || !LooksLikePointer(flags) ||
                    count == 0 || count > 0x100000 || stride < 8 || stride > 0x1000)
                {
                    log($"Entity pool: unexpected layout (count {count}, stride {stride}).");
                    return 0;
                }

                long size = (long)count * stride;
                if (size > 64L * 1024 * 1024)
                {
                    log($"Entity pool: entry array is too large ({size} bytes).");
                    return 0;
                }

                byte[] entries = engine.ReadGameMemory(array, (int)size);
                byte[] slotFlags = engine.ReadGameMemory(flags, (int)count);
                if (entries == null || entries.Length < (int)size ||
                    slotFlags == null || slotFlags.Length < (int)count)
                {
                    log("Entity pool: could not read the entry array or flags.");
                    return 0;
                }

                int step = (int)stride;
                for (int i = 0; i < (int)count; i++)
                {
                    ulong candidate = BitConverter.ToUInt64(entries, i * step + EntityPoolItem);
                    if (candidate != entity)
                        continue;

                    int handle = (i << 8) | slotFlags[i];
                    log($"Entity pool: 0x{entity:X} is slot {i}, flag byte 0x{slotFlags[i]:X2}.");
                    return handle;
                }

                return 0;
            }
            catch (Exception ex)
            {
                log("Could not resolve the entity handle from the pool: " + ex.Message);
                return 0;
            }
        }

        /// <summary>
        /// Checks the resolved handle with the game before any setter runs. A bad handle is the one
        /// thing that can take the game down, so an edit is refused if the entity cannot be seen.
        /// </summary>
        private bool HandleIsVehicle(int handle, ulong address, bool quiet = false)
        {
            if (handle == 0)
                return false;

            if (!engine.IsAvailable(VehicleNatives.DoesEntityExist))
                return true;

            try
            {
                ulong exists = engine.Call(VehicleNatives.DoesEntityExist, U(handle));
                if ((exists & 0xFF) == 0)
                {
                    if (!quiet)
                        log($"Handle {handle} for entity 0x{address:X} does not exist in the game; edit refused.");
                    return false;
                }

                if (!engine.IsAvailable(VehicleNatives.GetEntityType))
                    return true;

                ulong type = engine.Call(VehicleNatives.GetEntityType, U(handle));
                int entityType = unchecked((int)(uint)type);
                if (entityType != NativeVehicleType)
                {
                    if (!quiet)
                        log($"Handle {handle} is entity type {entityType} (1 = ped, 2 = vehicle, 3 = object), not a vehicle; edit refused.");
                    return false;
                }

                return true;
            }
            catch (Exception ex)
            {
                if (!quiet)
                    log("Could not validate the vehicle handle: " + ex.Message);
                return false;
            }
        }

        // ---- read ----------------------------------------------------------------------

        public VehicleSettings ReadSettings(VehicleEntity vehicle, OptionContext context)
        {
            // A stored car has no live entity; its settings come from the game's saved MPSV data.
            if (vehicle.Stored)
            {
                VehicleSettings stored = vehicle.Settings ?? saved.ReadSettings(
                    new SavedVehicle
                    {
                        Id = vehicle.SavedId,
                        ModelHash = vehicle.ModelHash,
                        Model = vehicle.Model,
                        Display = vehicle.Display,
                        Plate = vehicle.Plate,
                        Garage = vehicle.Garage,
                        Slot = vehicle.Slot
                    });

                if (stored == null)
                    throw new InvalidOperationException("The saved vehicle settings are not available.");

                context?.Tick(0, 1);
                context?.Tick(1, 1);
                return stored.Clone();
            }

            int handle = ResolveHandle(vehicle);
            if (handle == 0)
                throw new InvalidOperationException("The game did not return a script handle for this vehicle.");

            context?.Tick(0, 1);

            uint modelHash = vehicle.ModelHash;
            string model = vehicle.Model;

            // If the scan could not name the model (a DLC car missing from vehicles.txt), ask the
            // game. The pack needs a hash, or it cannot be injected again later.
            if (modelHash == 0 && engine.IsAvailable(VehicleNatives.GetModel))
            {
                try
                {
                    modelHash = unchecked((uint)CallInt(VehicleNatives.GetModel, handle));
                }
                catch (Exception ex)
                {
                    log("Could not read the vehicle model: " + ex.Message);
                }
            }

            if (modelHash != 0)
            {
                VehicleInfo info;
                if (VehicleCatalog.TryGetHash(modelHash, out info))
                {
                    model = info.Model;
                    vehicle.Model = info.Model;
                    vehicle.Display = info.Display;
                    vehicle.ClassName = info.ClassName;
                }
            }

            VehicleSettings settings = new VehicleSettings
            {
                Model = model,
                ModelHash = modelHash,
                Plate = ReadPlate(handle),
                PlateIndex = CallInt(VehicleNatives.GetPlateIndex, handle),
                WheelType = CallInt(VehicleNatives.GetWheelType, handle),
                WindowTint = CallInt(VehicleNatives.GetWindowTint, handle),
                Livery = CallInt(VehicleNatives.GetLivery, handle),
                ModKit = CallInt(VehicleNatives.GetModKit, handle),
                XenonColor = CallInt(VehicleNatives.GetXenonColour, handle),
                WriteModKit = false
            };

            // The game reports 255 when no xenon colour was set (headlights off/stock); writing that
            // index back would clamp to a real colour, so it becomes "leave alone".
            if (settings.XenonColor < 0 || settings.XenonColor > 12)
                settings.XenonColor = -1;

            // These two natives write through an output pointer, like GET_VEHICLE_COLOURS.
            settings.Interior = CallOut(VehicleNatives.GetExtraColour5, handle, 1)[0];
            settings.Dashboard = CallOut(VehicleNatives.GetExtraColour6, handle, 1)[0];

            int[] colours = CallOut(VehicleNatives.GetColours, handle, 2);
            settings.Primary = colours[0];
            settings.Secondary = colours[1];

            int[] extra = CallOut(VehicleNatives.GetExtraColours, handle, 2);
            settings.Pearlescent = extra[0];
            settings.WheelColor = extra[1];

            int[] primary = CallOut(VehicleNatives.GetCustomPrimary, handle, 3);
            settings.CustomPrimaryR = primary[0];
            settings.CustomPrimaryG = primary[1];
            settings.CustomPrimaryB = primary[2];
            settings.UseCustomPrimary = primary[0] != 0 || primary[1] != 0 || primary[2] != 0;

            int[] secondary = CallOut(VehicleNatives.GetCustomSecondary, handle, 3);
            settings.CustomSecondaryR = secondary[0];
            settings.CustomSecondaryG = secondary[1];
            settings.CustomSecondaryB = secondary[2];
            settings.UseCustomSecondary = secondary[0] != 0 || secondary[1] != 0 || secondary[2] != 0;

            int[] smoke = CallOut(VehicleNatives.GetSmoke, handle, 3);
            settings.SmokeR = smoke[0];
            settings.SmokeG = smoke[1];
            settings.SmokeB = smoke[2];

            // Every mod slot the car actually has. GET_NUM_VEHICLE_MODS tells which slots exist, so
            // an empty slot costs one call and is not queried twice.
            int[] counts = new int[VehicleSettings.ModSlots];
            int[] mods = new int[VehicleSettings.ModSlots];
            int withMods = 0;
            bool counted = engine.IsAvailable(VehicleNatives.GetNumMods);
            for (int slot = 0; slot < VehicleSettings.ModSlots && counted; slot++)
            {
                if (slot == 47)
                    continue;                       // unused slot in the game's mod table

                counts[slot] = ModCount(handle, slot);
                if (counts[slot] < 0)
                {
                    counted = false;                // no counts on this build: fall back below
                    break;
                }

                if (counts[slot] > 0)
                {
                    mods[slot] = CallInt(VehicleNatives.GetMod, handle, (ulong)slot);
                    withMods++;
                }
            }

            if (counted)
            {
                settings.SetMods(mods);
                settings.ModCounts = counts;
                log($"  mods: {withMods} of {VehicleSettings.ModSlots} slot(s) available on this vehicle.");
            }
            else
            {
                // Without slot counts only the named performance upgrades can be trusted; leaving
                // the full table unset means Apply writes just those and keeps the rest of the car.
                log("  mods: GET_NUM_VEHICLE_MODS is not available, reading the performance slots only.");
                settings.FrontWheels = CallInt(VehicleNatives.GetMod, handle, 23);
                settings.RearWheels = CallInt(VehicleNatives.GetMod, handle, 24);
                settings.Engine = CallInt(VehicleNatives.GetMod, handle, 11);
                settings.Brakes = CallInt(VehicleNatives.GetMod, handle, 12);
                settings.Transmission = CallInt(VehicleNatives.GetMod, handle, 13);
                settings.Suspension = CallInt(VehicleNatives.GetMod, handle, 15);
                settings.Armor = CallInt(VehicleNatives.GetMod, handle, 16);
                settings.Turbo = CallInt(VehicleNatives.GetMod, handle, 18) > 0;
                settings.Xenon = CallInt(VehicleNatives.GetMod, handle, 22) > 0;
                settings.TyreSmoke = CallInt(VehicleNatives.GetMod, handle, 20) > 0;
            }

            context?.Tick(1, 1);
            return settings;
        }

        private string ReadPlate(int handle)
        {
            if (engine.IsPs5 && engine.TryCallString(VehicleNatives.GetPlate, 16, out string captured, U(handle)))
                return captured.TrimEnd();

            ulong pointer = engine.Call(VehicleNatives.GetPlate, U(handle));
            if (!LooksLikePointer(pointer))
                return string.Empty;

            byte[] data = engine.ReadGameMemory(pointer, 16);
            if (data == null)
                return string.Empty;

            int length = 0;
            while (length < data.Length && data[length] != 0)
                length++;

            return Encoding.ASCII.GetString(data, 0, length).TrimEnd();
        }

        private int CallInt(string key, int handle, params ulong[] extra)
        {
            ulong[] args = new ulong[1 + extra.Length];
            args[0] = U(handle);
            Array.Copy(extra, 0, args, 1, extra.Length);
            TraceArgs(key, args);
            ulong value = engine.Call(key, args);
            return unchecked((int)(uint)value);
        }

        private int[] CallOut(string key, int handle, int count)
        {
            if (count < 1 || count > 3)
                throw new ArgumentOutOfRangeException(nameof(count));

            ulong address = engine.NativeScratch(ScratchOut);
            engine.WriteScratch(ScratchOut, new byte[count * 4]);

            ulong[] args = new ulong[1 + count];
            args[0] = U(handle);
            for (int i = 0; i < count; i++)
                args[i + 1] = address + (ulong)(i * 4);

            TraceArgs(key, args);
            engine.Call(key, args);

            byte[] data = engine.ReadGameMemory(address, count * 4);
            if (data == null || data.Length < count * 4)
                throw new InvalidOperationException("Could not read the native output buffer.");

            int[] values = new int[count];
            for (int i = 0; i < count; i++)
                values[i] = BitConverter.ToInt32(data, i * 4);

            return values;
        }

        // ---- write ---------------------------------------------------------------------

        public OptionResult Apply(VehicleEntity vehicle, VehicleSettings settings, OptionContext context)
        {
            return Apply(vehicle, settings, context, true);
        }

        public OptionResult Apply(VehicleEntity vehicle, VehicleSettings settings, OptionContext context, bool verify)
        {
            OptionResult result = new OptionResult();
            int handle = ResolveHandle(vehicle);
            if (handle == 0)
            {
                result.Failed++;
                result.Note = "The game did not return a script handle for this vehicle.";
                return result;
            }

            int oldPrimary = -1, oldSecondary = -1;
            if (verify && settings != null)
            {
                int[] before = ReadColours(handle, 0);
                if (before != null)
                {
                    oldPrimary = before[0];
                    oldSecondary = before[1];
                }
            }

            ApplyToHandle(handle, settings, context, result);

            // Owned/garage vehicles can have their variation restored by the game shortly after a
            // write, which makes a change show for about a second and then snap back. If the
            // colours read back exactly as they were before the write, apply them again.
            if (verify && result.Failed == 0 && settings != null && oldPrimary >= 0)
            {
                int primary = Clamp(settings.Primary, 0, 160);
                int secondary = Clamp(settings.Secondary, 0, 160);

                for (int attempt = 0; attempt < 3; attempt++)
                {
                    int[] now = ReadColours(handle, 1000);
                    if (now == null)
                        break;

                    if (now[0] == primary && now[1] == secondary)
                        break;

                    if (now[0] != oldPrimary || now[1] != oldSecondary)
                    {
                        log($"Colours read back as {now[0]}/{now[1]} (the game normalised the values); no retry.");
                        break;
                    }

                    log($"The game restored the old colours {now[0]}/{now[1]}; applying the values again.");
                    ApplyToHandle(handle, settings, context, result);
                }
            }

            result.Note = result.Failed == 0
                ? $"{result.Written} native write(s) applied to {vehicle.Title}"
                : $"{result.Written} applied, {result.Failed} failed";
            return result;
        }

        /// <summary>Waits, then reads the current primary/secondary colour indexes (null if unreadable).</summary>
        private int[] ReadColours(int handle, int delayMs)
        {
            if (!engine.IsAvailable(VehicleNatives.GetColours))
                return null;

            try
            {
                if (delayMs > 0)
                    Thread.Sleep(delayMs);
                return CallOut(VehicleNatives.GetColours, handle, 2);
            }
            catch (Exception ex)
            {
                log("Could not read the vehicle colours: " + ex.Message);
                return null;
            }
        }

        /// <summary>True when the last <see cref="Create"/> also stored the car in the saved garage list.</summary>
        public bool LastCreateStored { get; private set; }

        /// <summary>What happened to the last <see cref="Create"/> car's garage storage.</summary>
        public string LastStorageNote { get; private set; }

        /// <summary>
        /// Creates a vehicle with CREATE_VEHICLE and applies <paramref name="settings"/> to it.
        /// A car that is written into the game's garage data is not spawned at all; see
        /// <see cref="StoreVehicle"/>.
        /// </summary>
        public VehicleEntity Create(uint modelHash, VehicleSettings settings, GarageZone zone, int slot,
            OptionContext context, OptionResult result, IList<VehicleEntity> zoneVehicles = null,
            GarageProperty savedTarget = null)
        {
            LastCreateStored = false;
            LastStorageNote = null;

            // Store the car in the game's own garage list (the array behind "Manage Vehicles").
            // Single-player garages live in the save game, so only online properties are written.
            // An explicitly chosen saved garage is always written, even if its world interior is
            // unknown (garage pickers identify properties by name).
            bool storeInGarage = savedTarget != null ||
                (zone != null && !zone.IsWorld &&
                 !string.Equals(zone.Kind, "sp", StringComparison.OrdinalIgnoreCase));

            if (storeInGarage)
                return StoreVehicle(modelHash, settings, zone, zoneVehicles, savedTarget, result);

            if (!EnsureModelLoaded(modelHash, result))
                return null;

            float x, y, z, heading;
            float px, py, pz;
            bool playerKnown = TryReadPlayerPosition(out px, out py, out pz);

            // A property zone never reaches this point (it is written into the saved garage data
            // without spawning), so this is either "create at player" or a single-player garage.
            bool atPlayer = zone == null || zone.IsWorld || zone.IsProperty;

            if (!atPlayer)
            {
                if (playerKnown && zone.DistanceTo(px, py, pz) <= zone.Radius + 8f)
                {
                    // The player is standing in this garage, so drop the car beside them instead
                    // of at the zone centre (which can be behind a wall).
                    PlaceAroundPlayer(px, py, pz, slot, 0.75f, out x, out y, out z, out heading);
                }
                else
                {
                    double angle = (slot % 10) * (Math.PI * 2.0 / 10.0);
                    float radius = 2.5f + (slot / 10) * 2.5f;
                    x = zone.X + (float)Math.Cos(angle) * radius;
                    y = zone.Y + (float)Math.Sin(angle) * radius;
                    z = zone.Z + 0.75f;
                    heading = (float)(angle * 180.0 / Math.PI);
                }
            }
            else
            {
                if (!playerKnown)
                {
                    ReleaseModel(modelHash);
                    result.Failed++;
                    result.Note = "Could not read the player position.";
                    return null;
                }

                PlaceAroundPlayer(px, py, pz, slot, 1.0f, out x, out y, out z, out heading);
            }

            ulong raw;
            try
            {
                // isNetwork = 1: the game gives the vehicle a network id, which is what keeps it
                // alive in an online session. CREATE_VEHICLE returns 0 if the model is not streamed.
                ulong[] createArgs = { Float(modelHash), Float(x), Float(y), Float(z), Float(heading), 1, 0, 0 };
                TraceArgs(VehicleNatives.Create, createArgs);
                raw = engine.Call(VehicleNatives.Create, createArgs);
            }
            catch (Exception ex)
            {
                ReleaseModel(modelHash);
                result.Failed++;
                result.Note = "CREATE_VEHICLE failed: " + ex.Message;
                return null;
            }

            int handle = unchecked((int)(uint)raw);
            if (handle == 0)
            {
                ReleaseModel(modelHash);
                result.Failed++;
                result.Note = "CREATE_VEHICLE returned 0 (the model could not be streamed in).";
                log("CREATE_VEHICLE returned 0 for model 0x" + modelHash.ToString("X") + ".");
                return null;
            }

            log($"CREATE_VEHICLE -> handle {handle} (slot {handle >> 8}) at {x:0.0}, {y:0.0}, {z:0.0}.");
            context?.Tick(0, 1);

            try { TraceArgs(VehicleNatives.SetMissionEntity, new[] { U(handle), 1UL, 1UL }); engine.Call(VehicleNatives.SetMissionEntity, U(handle), 1, 1); result.Written++; }
            catch (Exception ex) { result.Failed++; log("SET_ENTITY_AS_MISSION_ENTITY: " + ex.Message); }

            try { TraceArgs(VehicleNatives.SetOnGround, new[] { U(handle) }); engine.Call(VehicleNatives.SetOnGround, U(handle)); result.Written++; }
            catch (Exception ex) { result.Failed++; log("SET_VEHICLE_ON_GROUND_PROPERLY: " + ex.Message); }

            // Mark the new vehicle as owned and storable so the garage keeps it instead of
            // treating it as an ambient vehicle that gets cleaned up.
            try { engine.Call(VehicleNatives.SetOwned, U(handle), 1); result.Written++; }
            catch (Exception ex) { log("SET_VEHICLE_HAS_BEEN_OWNED_BY_PLAYER: " + ex.Message); }

            try { engine.Call(VehicleNatives.CanSaveInGarage, U(handle), 1); result.Written++; }
            catch (Exception ex) { log("SET_VEHICLE_CAN_SAVE_IN_GARAGE: " + ex.Message); }

            try { engine.Call(VehicleNatives.SetFixed, U(handle)); result.Written++; }
            catch (Exception ex) { log("SET_VEHICLE_FIXED: " + ex.Message); }

            try { engine.Call(VehicleNatives.SetDirt, U(handle), Float(0f)); result.Written++; }
            catch (Exception ex) { log("SET_VEHICLE_DIRT_LEVEL: " + ex.Message); }

            ApplyToHandleVerified(handle, settings, context, result);

            try { engine.Call(VehicleNatives.SetOnGround, U(handle)); }
            catch (Exception ex) { log("SET_VEHICLE_ON_GROUND_PROPERLY (final): " + ex.Message); }

            ReleaseModel(modelHash);

            VehicleInfo info;
            VehicleCatalog.TryGetHash(modelHash, out info);
            result.Note = result.Failed == 0
                ? $"Created {info?.Label ?? ("vehicle " + modelHash.ToString("X"))} (handle {handle})"
                : $"Created vehicle {handle}, {result.Failed} call(s) failed";

            return new VehicleEntity
            {
                Handle = handle,
                ModelHash = modelHash,
                Model = info != null ? info.Model : string.Empty,
                Display = info != null ? info.Display : string.Empty,
                ClassName = info != null ? info.ClassName : string.Empty,
                X = x,
                Y = y,
                Z = z,
                Zone = zone
            };
        }

        /// <summary>
        /// Writes one car into the game's personal-vehicle array without spawning it. A stored car
        /// only exists in that array — the game spawns it itself when it needs to — so no live
        /// entity is created, no model is streamed and no vehicle-pool slot is taken. This is what
        /// a pack inject, "create in garage" and a duplicate into a garage use; a 20-car pack used
        /// to freeze the console after ~18 temporary spawns even when every copy was deleted again.
        /// </summary>
        private VehicleEntity StoreVehicle(uint modelHash, VehicleSettings settings, GarageZone zone,
            IList<VehicleEntity> zoneVehicles, GarageProperty savedTarget, OptionResult result)
        {
            VehicleInfo info;
            VehicleCatalog.TryGetHash(modelHash, out info);

            if (settings == null)
            {
                result.Failed++;
                result.Note = "The car has no settings to write, so it was not added to the garage.";
                return null;
            }

            if (modelHash == 0)
            {
                result.Failed++;
                result.Note = "The vehicle model hash is unknown, so the car was not added to the garage.";
                return null;
            }

            // The model is never streamed here, so at least make sure the hash belongs to a model
            // this build knows; an entry with a foreign hash cannot be spawned by the game.
            if (engine.IsAvailable(VehicleNatives.IsModelInCdImage))
            {
                try
                {
                    if ((engine.Call(VehicleNatives.IsModelInCdImage, U(modelHash)) & 0xFF) == 0)
                    {
                        result.Failed++;
                        result.Note = $"Model 0x{modelHash:X} is not in the game's model list, so it was not added to the garage.";
                        log(result.Note);
                        return null;
                    }
                }
                catch (Exception ex) { log("IS_MODEL_IN_CDIMAGE: " + ex.Message); }
            }

            try
            {
                if (!saved.AddVehicle(settings, modelHash, zone, zoneVehicles, savedTarget, out string note))
                {
                    LastStorageNote = note;
                    log("Garage storage: the car was not added to the garage: " + note);
                    result.Failed++;
                    result.Note = "The car was not added to the garage: " + note;
                    return null;
                }

                LastCreateStored = true;
                LastStorageNote = note;
                log("Garage storage: " + note + ".");
                result.Written++;
                result.Note = $"Stored {info?.Label ?? ("vehicle " + modelHash.ToString("X"))} in the garage";

                return new VehicleEntity
                {
                    Handle = 0,
                    Stored = true,
                    ModelHash = modelHash,
                    Model = info != null ? info.Model : string.Empty,
                    Display = info != null ? info.Display : string.Empty,
                    ClassName = info != null ? info.ClassName : string.Empty,
                    Zone = zone
                };
            }
            catch (Exception ex)
            {
                LastStorageNote = ex.Message;
                log("Garage storage: the garage write failed: " + ex.Message);
                result.Failed++;
                result.Note = "The garage write failed: " + ex.Message;
                return null;
            }
        }

        /// <summary>
        /// Position for a car created next to the player. Cars are spread over a ring (and over
        /// further rings when a pack has more than eight) so injected vehicles never share one
        /// spot with the player or with each other.
        /// </summary>
        private static void PlaceAroundPlayer(float px, float py, float pz, int slot, float height,
            out float x, out float y, out float z, out float heading)
        {
            int index = slot < 0 ? 0 : slot;
            double angle = (index % SpawnRing) * (Math.PI * 2.0 / SpawnRing);
            float radius = SpawnRadius + (index / SpawnRing) * SpawnSpacing;
            x = px + (float)Math.Cos(angle) * radius;
            y = py + (float)Math.Sin(angle) * radius;
            z = pz + height;
            heading = (float)(angle * 180.0 / Math.PI);
        }

        /// <summary>
        /// Requests a model and waits until the game reports it as loaded. CREATE_VEHICLE returns 0
        /// when the model is not streamed in, which is why a duplicate used to fail silently.
        /// </summary>
        private bool EnsureModelLoaded(uint modelHash, OptionResult result)
        {
            if (modelHash == 0)
            {
                result.Failed++;
                result.Note = "The vehicle model hash is unknown.";
                return false;
            }

            if (engine.IsAvailable(VehicleNatives.IsModelInCdImage))
            {
                try
                {
                    if ((engine.Call(VehicleNatives.IsModelInCdImage, U(modelHash)) & 0xFF) == 0)
                    {
                        result.Failed++;
                        result.Note = $"Model 0x{modelHash:X} is not in the game's model list.";
                        log(result.Note);
                        return false;
                    }
                }
                catch (Exception ex) { log("IS_MODEL_IN_CDIMAGE: " + ex.Message); }
            }

            if (engine.IsAvailable(VehicleNatives.IsModelValid))
            {
                try
                {
                    if ((engine.Call(VehicleNatives.IsModelValid, U(modelHash)) & 0xFF) == 0)
                    {
                        result.Failed++;
                        result.Note = $"Model 0x{modelHash:X} is not a valid model.";
                        log(result.Note);
                        return false;
                    }
                }
                catch (Exception ex) { log("IS_MODEL_VALID: " + ex.Message); }
            }

            if (!engine.IsAvailable(VehicleNatives.RequestModel) || !engine.IsAvailable(VehicleNatives.HasModelLoaded))
            {
                log("Model streaming natives are unavailable; trying CREATE_VEHICLE without a model request.");
                return true;
            }

            try
            {
                log($"Requesting model 0x{modelHash:X}...");
                for (int attempt = 0; attempt < 100; attempt++)
                {
                    if ((engine.Call(VehicleNatives.HasModelLoaded, U(modelHash)) & 0xFF) != 0)
                    {
                        log($"Model 0x{modelHash:X} loaded after {attempt * 50} ms.");
                        return true;
                    }

                    engine.Call(VehicleNatives.RequestModel, U(modelHash));
                    Thread.Sleep(50);
                }
            }
            catch (Exception ex)
            {
                log("REQUEST_MODEL/HAS_MODEL_LOADED: " + ex.Message);
            }

            result.Failed++;
            result.Note = $"Model 0x{modelHash:X} did not finish streaming (5 s).";
            log(result.Note);
            return false;
        }

        private void ReleaseModel(uint modelHash)
        {
            if (!engine.IsAvailable(VehicleNatives.ReleaseModel))
                return;

            try { engine.Call(VehicleNatives.ReleaseModel, U(modelHash)); }
            catch (Exception ex) { log("SET_MODEL_AS_NO_LONGER_NEEDED: " + ex.Message); }
        }

        public bool Delete(VehicleEntity vehicle)
        {
            int handle = ResolveHandle(vehicle);
            if (handle == 0)
                return false;

            if (!DeleteHandle(handle))
                return false;

            vehicle.Handle = 0;
            return true;
        }

        /// <summary>
        /// Removes a car that only exists in the game's saved garage data (it was never spawned, so
        /// there is no entity to delete). The garage slot and its personal-vehicle entry are cleared.
        /// </summary>
        public bool DeleteSaved(VehicleEntity vehicle, out string note)
        {
            note = null;
            if (vehicle == null || !vehicle.Stored)
            {
                note = "that is not a saved garage car";
                return false;
            }

            return saved.RemoveVehicle(vehicle.SavedId, out note);
        }

        /// <summary>Writes editor settings into a parked (not spawned) car's saved entry.</summary>
        public bool UpdateSaved(VehicleEntity vehicle, VehicleSettings settings, out string note)
        {
            note = null;
            if (vehicle == null || !vehicle.Stored)
            {
                note = "that is not a saved garage car";
                return false;
            }

            return saved.UpdateVehicle(vehicle.SavedId, settings, out note);
        }

        /// <summary>DELETE_VEHICLE on a raw handle (the native takes a pointer to the handle).</summary>
        private bool DeleteHandle(int handle)
        {
            if (handle == 0)
                return false;

            try
            {
                engine.WriteScratch(ScratchHandle, BitConverter.GetBytes(U(handle)));
                TraceArgs(VehicleNatives.Delete, new[] { engine.NativeScratch(ScratchHandle) });
                engine.Call(VehicleNatives.Delete, engine.NativeScratch(ScratchHandle));

                // DELETE_VEHICLE queues the removal; poll DOES_ENTITY_EXIST so a handle that did
                // not actually go away is never reported as deleted or reused.
                if (engine.IsAvailable(VehicleNatives.DoesEntityExist))
                {
                    for (int attempt = 0; attempt < 20; attempt++)
                    {
                        if ((engine.Call(VehicleNatives.DoesEntityExist, U(handle)) & 0xFF) == 0)
                            return true;
                        Thread.Sleep(100);
                    }

                    log($"DELETE_VEHICLE: handle {handle} still exists after 2 s; delete failed.");
                    return false;
                }

                return true;
            }
            catch (Exception ex)
            {
                log("DELETE_VEHICLE: " + ex.Message);
                return false;
            }
        }

        /// <summary>
        /// Applies <paramref name="settings"/> to a newly created vehicle and checks the colour
        /// indexes afterwards. The game can re-apply a freshly streamed vehicle's variation one
        /// or more frames after the write, which made injected garage cars lose the pack's
        /// colours; when the readback does not match, the values are applied again.
        /// </summary>
        private void ApplyToHandleVerified(int handle, VehicleSettings settings, OptionContext context, OptionResult result)
        {
            if (settings == null)
                return;

            ApplyToHandle(handle, settings, context, result);
            if (result.Failed != 0)
                return;

            int primary = Clamp(settings.Primary, 0, 160);
            int secondary = Clamp(settings.Secondary, 0, 160);

            for (int attempt = 0; attempt < 3; attempt++)
            {
                int[] now = ReadColours(handle, attempt == 0 ? 700 : 500);
                if (now == null || (now[0] == primary && now[1] == secondary))
                    return;

                log($"Colours read back as {now[0]}/{now[1]} instead of {primary}/{secondary}; " +
                    $"applying the packed values again ({attempt + 1}/3).");
                ApplyToHandle(handle, settings, context, result);
                if (result.Failed != 0)
                    return;
            }
        }

        private void ApplyToHandle(int handle, VehicleSettings settings, OptionContext context, OptionResult result)
        {
            if (settings == null)
                return;

            context?.Tick(0, 1);
            log($"Applying editor values to vehicle handle {handle}.");

            // Select the stock mod kit before anything else. Without an active mod kit the game
            // recomputes the vehicle from its saved variation on the next frame, so a colour/mod
            // write appears for a second and then snaps back to the old values.
            Set(result, VehicleNatives.SetModKit, U(handle), 0);

            int primary = Clamp(settings.Primary, 0, 160);
            int secondary = Clamp(settings.Secondary, 0, 160);
            int pearl = Clamp(settings.Pearlescent, 0, 160);
            int wheelColour = Clamp(settings.WheelColor, 0, 160);
            int interior = Clamp(settings.Interior, 0, 160);
            int dashboard = Clamp(settings.Dashboard, 0, 160);

            Set(result, VehicleNatives.SetColours, U(handle), U(primary), U(secondary));
            Set(result, VehicleNatives.SetExtraColours, U(handle), U(pearl), U(wheelColour));
            Set(result, VehicleNatives.SetExtraColour5, U(handle), U(interior));
            Set(result, VehicleNatives.SetExtraColour6, U(handle), U(dashboard));

            if (settings.UseCustomPrimary)
                Set(result, VehicleNatives.SetCustomPrimary, U(handle),
                    U(Clamp(settings.CustomPrimaryR, 0, 255)), U(Clamp(settings.CustomPrimaryG, 0, 255)),
                    U(Clamp(settings.CustomPrimaryB, 0, 255)));
            else
                Set(result, VehicleNatives.ClearCustomPrimary, U(handle));

            if (settings.UseCustomSecondary)
                Set(result, VehicleNatives.SetCustomSecondary, U(handle),
                    U(Clamp(settings.CustomSecondaryR, 0, 255)), U(Clamp(settings.CustomSecondaryG, 0, 255)),
                    U(Clamp(settings.CustomSecondaryB, 0, 255)));
            else
                Set(result, VehicleNatives.ClearCustomSecondary, U(handle));

            Set(result, VehicleNatives.SetWindowTint, U(handle), U(Clamp(settings.WindowTint, 0, 6)));

            // Wheel type changes clear the front/rear wheel slots, so set it before the wheel mods.
            Set(result, VehicleNatives.SetWheelType, U(handle), U(Clamp(settings.WheelType, 0, 11)));

            if (settings.Livery >= 0)
                Set(result, VehicleNatives.SetLivery, U(handle), U(Clamp(settings.Livery, 0, 255)));

            Set(result, VehicleNatives.SetPlateIndex, U(handle), U(Clamp(settings.PlateIndex, 0, 15)));

            string plate = (settings.Plate ?? string.Empty).Trim();
            if (plate.Length > 8)
                plate = plate.Substring(0, 8);
            if (plate.Length > 0)
            {
                try
                {
                    ulong text = engine.WriteScratchString(plate, ScratchString);
                    Set(result, VehicleNatives.SetPlate, U(handle), text);
                }
                catch (Exception ex)
                {
                    result.Failed++;
                    log("SET_VEHICLE_NUMBER_PLATE_TEXT: " + ex.Message);
                }
            }

            int[] mods = settings.EffectiveMods();
            bool fullTable = settings.Mods != null;
            for (int slot = 0; slot < VehicleSettings.ModSlots; slot++)
            {
                // Settings built by the WinForms editor carry only the named performance slots;
                // leave the rest of the car's mods untouched in that case.
                if (!fullTable && !IsNamedModSlot(slot))
                    continue;
                SetModSlot(result, handle, slot, mods[slot], settings.CustomTyres);
            }

            if (settings.XenonColor >= 0)
                Set(result, VehicleNatives.SetXenonColour, U(handle), U(Clamp(settings.XenonColor, 0, 12)));

            Set(result, VehicleNatives.SetSmoke, U(handle),
                U(Clamp(settings.SmokeR, 0, 255)), U(Clamp(settings.SmokeG, 0, 255)), U(Clamp(settings.SmokeB, 0, 255)));

            if (settings.WriteNeon)
            {
                // Four separate lights (left, right, front, back) sharing one colour.
                for (int i = 0; i < VehicleSettings.NeonLightCount; i++)
                {
                    bool on = settings.NeonOn != null && i < settings.NeonOn.Length && settings.NeonOn[i];
                    Set(result, VehicleNatives.SetNeonEnabled, U(handle), U(i), on ? 1UL : 0UL);
                }

                Set(result, VehicleNatives.SetNeonColour, U(handle),
                    U(Clamp(settings.NeonR, 0, 255)), U(Clamp(settings.NeonG, 0, 255)), U(Clamp(settings.NeonB, 0, 255)));
            }

            if (settings.BulletproofTyres >= 0)
                Set(result, VehicleNatives.SetTyresCanBurst, U(handle), settings.BulletproofTyres > 0 ? 0UL : 1UL);

            // Transient light states: -1 leaves the car as it is.
            if (settings.BrakeLights >= 0)
                Set(result, VehicleNatives.SetBrakeLights, U(handle), settings.BrakeLights > 0 ? 1UL : 0UL);

            if (settings.IndicatorLights >= 0)
            {
                // turnSignal: 0 = left, 1 = right.
                Set(result, VehicleNatives.SetIndicatorLights, U(handle), 0, settings.IndicatorLights > 0 ? 1UL : 0UL);
                Set(result, VehicleNatives.SetIndicatorLights, U(handle), 1, settings.IndicatorLights > 0 ? 1UL : 0UL);
            }

            if (settings.Handbrake >= 0)
                Set(result, VehicleNatives.SetHandbrake, U(handle), settings.Handbrake > 0 ? 1UL : 0UL);

            if (settings.Lights >= 0)
                Set(result, VehicleNatives.SetLights, U(handle), U(Clamp(settings.Lights, 0, 2)));

            if (settings.FullBeam >= 0)
                Set(result, VehicleNatives.SetFullBeam, U(handle), settings.FullBeam > 0 ? 1UL : 0UL);

            // SET_VEHICLE_MOD_KIT takes a kit *index*, not a hash. A hash-looking value would
            // corrupt the slots, so it is refused instead of clamped.
            if (settings.WriteModKit && settings.ModKit > 0)
            {
                if (settings.ModKit > 255)
                    log($"  mod kit {settings.ModKit} looks like a hash; SET_VEHICLE_MOD_KIT expects an index (0-255), skipped.");
                else
                    Set(result, VehicleNatives.SetModKit, U(handle), U(settings.ModKit));
            }

            context?.Tick(1, 1);
        }

        /// <summary>True for the mod slots the named Engine/Brakes/.../Xenon fields map to.</summary>
        private static bool IsNamedModSlot(int slot)
        {
            return slot == 11 || slot == 12 || slot == 13 || slot == 15 || slot == 16 ||
                   slot == VehicleSettings.ModToggleTurbo ||
                   slot == VehicleSettings.ModToggleTyreSmoke ||
                   slot == VehicleSettings.ModToggleXenon ||
                   slot == VehicleSettings.ModFrontWheels ||
                   slot == VehicleSettings.ModRearWheels;
        }

        /// <summary>
        /// Writes one LSC mod slot. -1 removes the mod, the three toggle slots (turbo, tyre smoke,
        /// xenon) go through TOGGLE_VEHICLE_MOD, and every other slot through SET_VEHICLE_MOD.
        /// </summary>
        private void SetModSlot(OptionResult result, int handle, int slot, int index, bool customTyres)
        {
            if (slot == 47)
                return;                             // unused slot in the game's mod table

            if (index < 0)
            {
                if (engine.IsAvailable(VehicleNatives.RemoveMod))
                    Set(result, VehicleNatives.RemoveMod, U(handle), U(slot));
                return;
            }

            // SET_VEHICLE_MOD indexes into the vehicle's mod slots. Asking the game first keeps an
            // out-of-range index (from an old pack or a stale read) from corrupting the slots.
            int slots = ModCount(handle, slot);
            if (slots == 0)
            {
                log($"  mod {slot}: this vehicle has no such slot, skipped.");
                return;
            }

            if (slots > 0 && index >= slots)
            {
                log($"  mod {slot}: index {index} is outside 0..{slots - 1}, clamped.");
                index = slots - 1;
            }

            bool toggle = slot == VehicleSettings.ModToggleTurbo ||
                          slot == VehicleSettings.ModToggleTyreSmoke ||
                          slot == VehicleSettings.ModToggleXenon;
            if (toggle && engine.IsAvailable(VehicleNatives.ToggleMod))
            {
                Set(result, VehicleNatives.ToggleMod, U(handle), U(slot), index > 0 ? 1UL : 0UL);
                return;
            }

            // The 4th argument is the custom-tyre flag, which only applies to the two wheel slots.
            bool tyreSlot = slot == VehicleSettings.ModFrontWheels || slot == VehicleSettings.ModRearWheels;
            Set(result, VehicleNatives.SetMod, U(handle), U(slot), U(index), tyreSlot && customTyres ? 1UL : 0UL);
        }

        private int ModCount(int handle, int modType)
        {
            if (!engine.IsAvailable(VehicleNatives.GetNumMods))
                return -1;

            try
            {
                TraceArgs(VehicleNatives.GetNumMods, new[] { U(handle), U(modType) });
                ulong value = engine.Call(VehicleNatives.GetNumMods, U(handle), U(modType));
                return unchecked((int)(uint)value);
            }
            catch (Exception ex)
            {
                log($"GET_NUM_VEHICLE_MODS({modType}): {ex.Message}");
                return -1;
            }
        }

        private void Set(OptionResult result, string key, params ulong[] args)
        {
            TraceArgs(key, args);
            try
            {
                engine.Call(key, args);
                result.Written++;
            }
            catch (Exception ex)
            {
                result.Failed++;
                log($"{key}: {ex.Message}");
            }
        }

        private void TraceArgs(string key, ulong[] args)
        {
            string call = args == null || args.Length == 0
                ? key + "()"
                : key + "(" + string.Join(", ", args.Select(FormatArg)) + ")";
            log("  native " + call);
        }

        private static string FormatArg(ulong value)
        {
            return value > 0xFFFF ? "0x" + value.ToString("X") : value.ToString();
        }

        private static int Clamp(int value, int minimum, int maximum)
        {
            if (value < minimum)
                return minimum;
            if (value > maximum)
                return maximum;
            return value;
        }

        // ---- helpers -------------------------------------------------------------------

        public bool TryReadPlayerPosition(out float x, out float y, out float z)
        {
            x = y = z = 0f;
            if (engine.IsPs5)
            {
                // PS5 1.11: the 1.57 player.factory anchor does not exist; the game's own
                // natives give the local ped handle and its position (8-byte return slots).
                if (!engine.IsAvailable(HandlerKeys.PlayerPedId) ||
                    !engine.IsAvailable(HandlerKeys.PlayerEntityCoords))
                    return false;

                ulong handle = engine.Call(HandlerKeys.PlayerPedId);
                if (handle == 0)
                    return false;

                return engine.TryCallVec3(HandlerKeys.PlayerEntityCoords, out x, out y, out z, handle, 1) &&
                       !float.IsNaN(x) && !float.IsNaN(y) && !float.IsNaN(z);
            }

            ulong factory = ReadQword(engine.GlobalAddress(PlayerFactoryRoot));
            if (!LooksLikePointer(factory))
                return false;

            ulong ped = ReadQword(factory + 0x8);
            if (!LooksLikePointer(ped))
                return false;

            byte[] data = engine.ReadGameMemory(ped + 0x90, 12);
            if (data == null || data.Length < 12)
                return false;

            x = BitConverter.ToSingle(data, 0);
            y = BitConverter.ToSingle(data, 4);
            z = BitConverter.ToSingle(data, 8);
            return !float.IsNaN(x) && !float.IsNaN(y) && !float.IsNaN(z);
        }

        private ulong ReadQword(ulong address)
        {
            byte[] data = engine.ReadGameMemory(address, 8);
            return data != null && data.Length >= 8 ? BitConverter.ToUInt64(data, 0) : 0;
        }

        private uint ReadUInt32(ulong address)
        {
            byte[] data = engine.ReadGameMemory(address, 4);
            return data != null && data.Length >= 4 ? BitConverter.ToUInt32(data, 0) : 0;
        }

        private ushort ReadUInt16(ulong address)
        {
            byte[] data = engine.ReadGameMemory(address, 2);
            return data != null && data.Length >= 2 ? BitConverter.ToUInt16(data, 0) : (ushort)0;
        }

        private static bool LooksLikePointer(ulong value)
        {
            return value > 0x10000 && value < 0x0000800000000000;
        }

        private static ulong U(int value)
        {
            return unchecked((uint)value);
        }

        private static ulong U(uint value)
        {
            return value;
        }

        private static ulong Float(uint value)
        {
            return value;
        }

        private static ulong Float(float value)
        {
            return BitConverter.ToUInt32(BitConverter.GetBytes(value), 0);
        }
    }
}
