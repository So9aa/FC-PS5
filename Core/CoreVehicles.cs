using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Arise_RTM
{
    /// <summary>
    /// Vehicle editor commands of the core. Same GtaGarage / VehiclePack logic as Ui/VehiclePanel.cs; vehicles and
    /// zones are addressed by an integer id / a zone key because the UI process only holds JSON.
    /// </summary>
    internal sealed partial class CoreServer
    {
        private const string AutoSavedGarage = "Auto - match the garage the car is in";

        private readonly List<GarageZone> zones = new List<GarageZone>();
        private readonly GarageZone worldZone = GarageZone.World();
        private readonly Dictionary<int, VehicleEntity> vehicleById = new Dictionary<int, VehicleEntity>();
        private readonly Dictionary<VehicleEntity, int> idOfVehicle = new Dictionary<VehicleEntity, int>();
        private int nextVehicleId = 1;
        private GtaGarage garage;
        private GarageScan scan;
        private string savedSummary = "Saved garages: press Read garage to load the game's garage list.";
        private List<SessionPlayer> lastPlayers = new List<SessionPlayer>();

        private GtaGarage Garage => garage ?? (garage = new GtaGarage(engine, Log));

        private void LoadVehicleCatalogs()
        {
            VehicleCatalog.Load(Path.Combine(baseDirectory, "vehicles.txt"));
            GarageCatalog.Load(Path.Combine(baseDirectory, "garages.txt"));
            zones.Clear();
            zones.AddRange(GarageCatalog.Zones);
        }

        private void ResetVehicleState()
        {
            garage = null;
            scan = null;
            vehicleById.Clear();
            idOfVehicle.Clear();
            lastPlayers = new List<SessionPlayer>();
            savedSummary = "Saved garages: not connected.";
        }

        // ---- ids / zones ---------------------------------------------------------------

        private int IdOf(VehicleEntity v)
        {
            if (!idOfVehicle.TryGetValue(v, out int id))
            {
                id = nextVehicleId++;
                idOfVehicle[v] = id;
                vehicleById[id] = v;
            }

            return id;
        }

        private VehicleEntity VehicleArg(Dictionary<string, object> a)
        {
            int id = (int)Num(a, "vehicle", -1);
            return vehicleById.TryGetValue(id, out VehicleEntity v) ? v : null;
        }

        private GarageZone ZoneByKey(string key)
        {
            if (string.IsNullOrEmpty(key) || string.Equals(key, GarageZone.WorldKey, StringComparison.OrdinalIgnoreCase))
                return worldZone;

            if (GarageZone.IsPropertyKey(key))
            {
                GarageProperty p = Garage.Saved.MpsvReady ? Garage.Saved.PropertyByIndex(GarageZone.PropertyIndexFromKey(key)) : null;
                return p != null ? GarageZone.ForProperty(p) : null;
            }

            GarageZone found = zones.FirstOrDefault(z => string.Equals(z.Key, key, StringComparison.OrdinalIgnoreCase));
            if (found != null || scan == null)
                return found;

            return new[] { scan.CurrentZone, scan.SavedZone, scan.AllLiveZone, scan.CurrentAllZone }
                .FirstOrDefault(z => z != null && string.Equals(z.Key, key, StringComparison.OrdinalIgnoreCase));
        }

        /// <summary>The same list the WinForms garage box shows (see VehiclePanel.PopulateGarageBox).</summary>
        private List<GarageZone> BuildZoneList(bool showAll)
        {
            List<GarageZone> list = new List<GarageZone>();
            string currentKey = scan?.CurrentZone?.Key;
            foreach (GarageZone zone in zones)
                if (showAll || GarageCatalog.IsDetected(zone.Key) ||
                    (currentKey != null && string.Equals(zone.Key, currentKey, StringComparison.OrdinalIgnoreCase)))
                    list.Add(zone);

            void AddNew(GarageZone zone)
            {
                if (zone != null && !list.Any(z => string.Equals(z.Key, zone.Key, StringComparison.OrdinalIgnoreCase)))
                    list.Add(zone);
            }

            if (Garage.Saved.MpsvReady)
                foreach (GarageZone propertyZone in Garage.Saved.GarageZones(true))
                    AddNew(propertyZone);

            if (scan != null)
            {
                if (scan.CurrentZone != null && !scan.CurrentZone.IsWorld)
                    AddNew(scan.CurrentZone);
                AddNew(scan.CurrentAllZone);
                AddNew(scan.SavedZone);
                AddNew(scan.AllLiveZone);
            }

            AddNew(worldZone);
            return list;
        }

        private List<Dictionary<string, object>> ZoneRows(List<GarageZone> list)
        {
            return list.Select(z => new Dictionary<string, object>
            {
                { "key", z.Key }, { "name", z.Label }, { "kind", z.Kind },
                { "count", scan != null ? scan.ForZone(z).Count : 0 },
                { "virtual", GarageZone.IsVirtualKey(z.Key) }, { "world", z.IsWorld }, { "property", z.IsProperty }
            }).ToList();
        }

        private List<Dictionary<string, object>> PropertyRows()
        {
            if (!Garage.Saved.MpsvReady)
                return new List<Dictionary<string, object>>();

            return Garage.Saved.SnapshotProperties().OrderByDescending(p => p.Used).ThenBy(p => p.Index)
                .Select(p => new Dictionary<string, object>
                {
                    { "index", p.Index }, { "name", p.Label }, { "size", p.Size }, { "used", p.Used }, { "free", p.Free }
                }).ToList();
        }

        private GarageProperty SavedArg(Dictionary<string, object> a)
        {
            int index = (int)Num(a, "saved", -1);
            return index >= 0 && Garage.Saved.MpsvReady ? Garage.Saved.PropertyByIndex(index) : null;
        }

        private GarageProperty SavedTargetForZone(GarageProperty selected, GarageZone zone)
        {
            if (selected != null)
                return selected;
            if (zone == null || zone.IsWorld || GarageZone.IsVirtualKey(zone.Key))
                return null;
            if (zone.IsProperty)
                return Garage.Saved.PropertyByIndex(zone.PropertyIndex);

            List<VehicleEntity> inZone = scan?.ForZone(zone);
            return Garage.Saved.PropertyForZone(zone.Name, zone.Key, zone.Capacity, inZone);
        }

        // ---- running vehicle work -------------------------------------------------------

        /// <summary>RunOption wrapper: the reply is ok when the work ran and set <paramref name="ok"/>, with the work's own note as message.</summary>
        private Dictionary<string, object> RunVehicle(string title, Dictionary<string, object> a, IEnumerable<string> required,
            Func<OptionContext, OptionResult> work, Func<bool> ok, Func<string> note)
        {
            bool ran = false;
            Dictionary<string, object> reply = RunOption(title, a, required, VehicleNatives.All, ctx =>
            {
                ran = true;
                return work(ctx);
            }, false, false);

            if (ran)
            {
                reply["ok"] = ok();
                string text = note();
                if (!string.IsNullOrEmpty(text))
                    reply["msg"] = text;
            }

            return reply;
        }

        /// <summary>
        /// True when a failed vehicle write looks like the console dropped off (timeouts on the
        /// debug connection) rather than the garage refusing the entry.
        /// </summary>
        private static bool LooksLikeConsoleFailure(string note)
        {
            if (string.IsNullOrEmpty(note))
                return true;

            return note.IndexOf("connection", StringComparison.OrdinalIgnoreCase) >= 0
                || note.IndexOf("did not properly respond", StringComparison.OrdinalIgnoreCase) >= 0
                || note.IndexOf("timed out", StringComparison.OrdinalIgnoreCase) >= 0
                || note.IndexOf("streaming", StringComparison.OrdinalIgnoreCase) >= 0
                || note.IndexOf("CREATE_VEHICLE", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private void Track(VehicleEntity created)
        {
            if (scan == null || created == null)
                return;

            // A car that was written into the garage data is never spawned; it is listed by the
            // next "Read garage", so adding it here as well would show it twice.
            if (created.Handle == 0 && created.Stored)
                return;

            scan.Vehicles.Add(created);
            if (created.Zone != null && !created.Zone.IsWorld)
            {
                if (!scan.ByZone.TryGetValue(created.Zone.Key, out List<VehicleEntity> list))
                    scan.ByZone[created.Zone.Key] = list = new List<VehicleEntity>();

                list.Add(created);
                if (created.Zone.Capacity > 0 && list.Count > created.Zone.Capacity)
                    list.RemoveRange(created.Zone.Capacity, list.Count - created.Zone.Capacity);
            }
            else
            {
                scan.World.Add(created);
            }
        }

        private VehicleSettings SettingsArg(Dictionary<string, object> a)
        {
            return a.ContainsKey("settings") && a["settings"] != null
                ? json.ConvertToType<VehicleSettings>(a["settings"])
                : new VehicleSettings();
        }

        // ---- commands -------------------------------------------------------------------

        private Dictionary<string, object> GarageZonesCmd(Dictionary<string, object> a)
        {
            if (!gameReady)
                return Reply(false, "Connect to the game first.");

            bool ok = false;
            Dictionary<string, object> reply = RunVehicle("Read saved garages", a, new string[0], ctx =>
            {
                ok = Garage.Saved.Ready || Garage.Saved.Locate();
                savedSummary = ok ? "Saved garages: " + Garage.Saved.Summary() : "Saved garages: " + (Garage.Saved.LastError ?? "not located");
                return new OptionResult { Written = ok ? 1 : 0, Note = savedSummary };
            }, () => ok, () => savedSummary);
            FillGarageState(reply, Bool(a, "showAll"));
            return reply;
        }

        private void FillGarageState(Dictionary<string, object> reply, bool showAll)
        {
            List<GarageZone> list = BuildZoneList(showAll);
            reply["zones"] = ZoneRows(list);
            reply["saved"] = PropertyRows();
            reply["savedInfo"] = savedSummary;
            reply["current"] = scan?.CurrentZone?.Key ?? string.Empty;
            reply["currentName"] = scan?.CurrentZone?.Name ?? string.Empty;
            reply["liveCount"] = scan != null ? scan.Vehicles.Count : 0;
            reply["inGarages"] = scan != null ? scan.ZoneVehicleCount : 0;
            reply["catalog"] = $"{VehicleCatalog.All.Count:N0} vehicle models, {zones.Count} garage zones ({GarageCatalog.Detected.Count} detected).";

            // The zone to show first, as the WinForms Read garage picked it.
            string pick = string.Empty;
            if (scan?.CurrentZone != null)
            {
                pick = scan.CurrentZone.Key;
                if (scan.ForZone(scan.CurrentZone).Count == 0)
                {
                    if (scan.CurrentAllZone != null && scan.ForZone(scan.CurrentAllZone).Count > 0)
                        pick = scan.CurrentAllZone.Key;
                    else if (scan.SavedZone != null && scan.ForZone(scan.SavedZone).Count > 0)
                        pick = scan.SavedZone.Key;
                }
            }

            reply["pick"] = pick;
        }

        private Dictionary<string, object> GarageRead(Dictionary<string, object> a)
        {
            GarageScan found = null;
            Dictionary<string, object> reply = RunVehicle("Read garage", a, VehicleNatives.Scan, ctx =>
            {
                try
                {
                    if (Garage.Saved.Ready && Garage.Saved.Refresh())
                        savedSummary = "Saved garages: " + Garage.Saved.Summary();
                    else if (Garage.LocateSaved())
                        savedSummary = "Saved garages: " + Garage.Saved.Summary();
                    else
                        savedSummary = "Saved garages: " + (Garage.Saved.LastError ?? "not located");
                }
                catch (Exception ex)
                {
                    savedSummary = "Saved garages: " + ex.Message;
                }

                found = Garage.Scan(zones, ctx.Tick);
                return new OptionResult { Written = found.Vehicles.Count, Note = $"{found.Vehicles.Count} live vehicles in {found.ByZone.Count} garage zones" };
            }, () => found != null, () => found != null ? $"{found.Vehicles.Count} live vehicles in {found.ByZone.Count} garage zones." : null);

            if (found != null)
            {
                scan = found;
                vehicleById.Clear();
                idOfVehicle.Clear();
                Log(found.CurrentZone != null ? "Garage: the player is inside " + found.CurrentZone.Name + "." :
                    "Garage: no garage interior was detected around the player; saved garages are listed by name.");
            }

            FillGarageState(reply, Bool(a, "showAll"));
            return reply;
        }

        private Dictionary<string, object> VehicleList(Dictionary<string, object> a)
        {
            if (scan == null)
                return Reply(false, "Press Read garage first.");

            GarageZone zone = ZoneByKey(Str(a, "zone")) ?? worldZone;
            List<Dictionary<string, object>> rows = new List<Dictionary<string, object>>();
            foreach (VehicleEntity v in scan.ForZone(zone))
            {
                rows.Add(new Dictionary<string, object>
                {
                    { "id", IdOf(v) }, { "title", v.Title }, { "stored", v.Stored },
                    { "class", v.Stored ? "saved garage" : (string.IsNullOrWhiteSpace(v.ClassName) ? "-" : v.ClassName) },
                    { "distance", v.Stored ? -1 : (zone.IsWorld ? -1 : (GarageZone.IsVirtualKey(zone.Key) ? v.PlayerDistance : v.Distance)) },
                    { "plate", v.Plate ?? string.Empty },
                    { "tip", v.Stored ? (string.IsNullOrWhiteSpace(v.Garage) ? "Stored in the game's saved garage data (not spawned)." : $"Stored in {v.Garage} slot {v.Slot} (not spawned).") : string.Empty },
                    { "model", v.Model ?? string.Empty }
                });
            }

            Dictionary<string, object> reply = Reply(true, $"{rows.Count} vehicle(s).");
            reply["vehicles"] = rows;
            reply["zone"] = zone.Key;
            return reply;
        }

        private static Dictionary<string, object> VehicleInfoReply(VehicleEntity v)
        {
            if (v.ModelHash != 0)
            {
                VehicleInfo vi;
                if (VehicleCatalog.TryGetHash(v.ModelHash, out vi))
                {
                    var rows = new Dictionary<string, object>
                    {
                        { "model", string.IsNullOrWhiteSpace(v.Model) ? vi.Model : v.Model },
                        { "display", string.IsNullOrWhiteSpace(v.Display) ? vi.Display : v.Display },
                        { "class", string.IsNullOrWhiteSpace(v.ClassName) ? vi.ClassName : v.ClassName },
                        { "hash", "0x" + v.ModelHash.ToString("X8") },
                        { "manufacturer", vi.Manufacturer },
                        { "type", vi.Type },
                        { "garage", string.IsNullOrWhiteSpace(v.Garage) ? (v.Zone != null ? v.Zone.Name : string.Empty) : (v.Stored ? v.Garage + " slot " + v.Slot : v.Garage) }
                    };
                    return rows;
                }
            }

            return new Dictionary<string, object>
            {
                { "model", v.Model ?? string.Empty },
                { "display", v.Display ?? string.Empty },
                { "class", v.ClassName ?? string.Empty },
                { "hash", v.ModelHash != 0 ? "0x" + v.ModelHash.ToString("X8") : string.Empty },
                { "manufacturer", string.Empty },
                { "type", string.Empty },
                { "garage", string.IsNullOrWhiteSpace(v.Garage) ? (v.Zone != null ? v.Zone.Name : string.Empty) : (v.Stored ? v.Garage + " slot " + v.Slot : v.Garage) }
            };
        }

        private Dictionary<string, object> VehicleRead(Dictionary<string, object> a)
        {
            VehicleEntity v = VehicleArg(a);
            if (v == null)
                return Reply(false, "That vehicle is no longer in the list. Press Read garage.");

            VehicleSettings s = null;
            Dictionary<string, object> reply = RunVehicle("Read vehicle", a, VehicleNatives.Read, ctx =>
            {
                s = Garage.ReadSettings(v, ctx);
                return new OptionResult { Written = 1, Note = $"{v.Title} read" };
            }, () => s != null, () => s != null ? $"{v.Title} read." : null);

            if (s != null)
            {
                reply["settings"] = s;
                reply["info"] = VehicleInfoReply(v);
            }
            return reply;
        }

        private Dictionary<string, object> VehicleApply(Dictionary<string, object> a)
        {
            VehicleEntity v = VehicleArg(a);
            if (v == null)
                return Reply(false, "That vehicle is no longer in the list. Press Read garage.");

            VehicleSettings s = SettingsArg(a);

            // A stored car has no entity to call natives on, so its saved entry is rewritten instead.
            if (v.Stored)
            {
                string note = null;
                bool written = false;
                Dictionary<string, object> storedReply = RunVehicle($"Apply to {v.Title}", a, new string[0], ctx =>
                {
                    written = Garage.UpdateSaved(v, s, out note);
                    return new OptionResult
                    {
                        Written = written ? 1 : 0,
                        Failed = written ? 0 : 1,
                        Note = note
                    };
                }, () => written, () => written
                    ? $"{v.Title}: settings saved in the garage."
                    : (note ?? "The saved car could not be updated."));

                if (written)
                    v.Settings = s;
                return storedReply;
            }

            OptionResult r = null;
            return RunVehicle($"Apply to {v.Title}", a, VehicleNatives.Edit, ctx => r = Garage.Apply(v, s, ctx),
                () => r != null && r.Failed == 0, () => r != null ? $"{v.Title}: {r.Summary}" : null);
        }

        private Dictionary<string, object> VehicleApplyAll(Dictionary<string, object> a)
        {
            if (scan == null)
                return Reply(false, "Press Read garage first.");

            GarageZone zone = ZoneByKey(Str(a, "zone")) ?? worldZone;
            List<VehicleEntity> list = scan.ForZone(zone).ToList();
            if (list.Count == 0)
                return Reply(false, "There are no vehicles in the selected garage.");

            VehicleSettings s = SettingsArg(a);
            OptionResult total = new OptionResult();
            string lastNote = null;
            return RunVehicle($"Apply to {list.Count} vehicles", a, VehicleNatives.Edit, ctx =>
            {
                for (int i = 0; i < list.Count; i++)
                {
                    ctx.Tick(i, list.Count);
                    if (list[i].Stored)
                    {
                        // Parked cars are edited in the saved garage data, live ones through natives.
                        if (!Garage.UpdateSaved(list[i], s, out string storedNote))
                        {
                            total.Failed++;
                            lastNote = storedNote;
                            continue;
                        }

                        list[i].Settings = s;
                        total.Written++;
                        continue;
                    }

                    OptionResult one = Garage.Apply(list[i], s, null, false);
                    total.Written += one.Written;
                    total.Failed += one.Failed;
                }

                total.Note = $"{list.Count} vehicle(s): {total.Written} writes, {total.Failed} failed" +
                             (string.IsNullOrEmpty(lastNote) ? string.Empty : " (" + lastNote + ")");
                return total;
            }, () => total.Written > 0, () => total.Note);
        }

        private Dictionary<string, object> VehicleCreate(Dictionary<string, object> a)
        {
            if (!VehicleCatalog.TryGetModel(Str(a, "model"), out VehicleInfo info))
                return Reply(false, "Choose a vehicle model first.");

            bool inGarage = Bool(a, "inGarage", true);
            GarageProperty explicitSaved = gameReady ? SavedArg(a) : null;
            GarageZone zone = inGarage ? ZoneByKey(Str(a, "zone")) : worldZone;
            if (inGarage && (zone == null || zone.IsWorld))
                zone = explicitSaved != null ? GarageZone.ForProperty(explicitSaved) : scan?.CurrentZone;
            if (inGarage && (zone == null || zone.IsWorld))
                return Reply(false, "Choose a garage first, or pick a saved garage in the list, or use Create at player.");

            VehicleSettings s = SettingsArg(a);
            s.Model = info.Model;
            s.ModelHash = info.Hash;
            List<VehicleEntity> inZone = scan?.ForZone(zone);
            int slot = inZone?.Count ?? 0;
            GarageProperty savedTarget = inGarage ? SavedTargetForZone(explicitSaved, zone) : null;

            VehicleEntity created = null;
            OptionResult result = new OptionResult();
            Dictionary<string, object> reply = RunVehicle($"Create {info.Label}", a, VehicleNatives.Spawn, ctx =>
            {
                created = Garage.Create(info.Hash, s, zone, slot, ctx, result, inZone, savedTarget);
                return result;
            }, () => created != null, () => created != null ? $"Created {info.Label}." : (result.Note ?? "The vehicle could not be created."));

            if (created != null)
            {
                Track(created);
                reply["storedNote"] = Garage.LastCreateStored ? "stored in the saved garage" : (Garage.LastStorageNote ?? string.Empty);
            }

            return reply;
        }

        private Dictionary<string, object> VehicleDuplicate(Dictionary<string, object> a)
        {
            VehicleEntity source = VehicleArg(a);
            if (source == null)
                return Reply(false, "That vehicle is no longer in the list. Press Read garage.");
            if (source.ModelHash == 0)
                return Reply(false, "The model of this vehicle could not be identified, so it cannot be duplicated.");

            GarageZone zone = source.Zone;
            if (zone == null || zone.IsWorld)
            {
                GarageZone selected = ZoneByKey(Str(a, "zone"));
                zone = selected != null && !selected.IsWorld ? selected : (source.Zone ?? worldZone);
            }

            List<VehicleEntity> inZone = scan?.ForZone(zone);
            int slot = inZone?.Count ?? 0;

            // A car that only exists in the saved garage data is copied into the same garage: the
            // "saved garage cars" view groups every property, so it cannot name the target itself.
            GarageProperty savedTarget = SavedTargetForZone(SavedArg(a), zone);
            if (source.Stored && savedTarget == null)
            {
                savedTarget = Garage.Saved.PropertyOfVehicle(source.SavedId);
                if (savedTarget != null)
                {
                    zone = GarageZone.ForProperty(savedTarget) ?? zone;
                    inZone = scan?.ForZone(zone);
                    slot = inZone?.Count ?? 0;
                }
            }

            // A stored copy is written straight into the saved garage data, so no native is needed.
            List<string> required = source.Stored
                ? new List<string>()
                : VehicleNatives.Read.Concat(VehicleNatives.Spawn).Distinct().ToList();

            VehicleEntity created = null;
            OptionResult result = new OptionResult();
            Dictionary<string, object> reply = RunVehicle($"Duplicate {source.Title}", a, required, ctx =>
            {
                VehicleSettings s = Garage.ReadSettings(source, null);
                created = Garage.Create(source.ModelHash, s, zone, slot, ctx, result, inZone, savedTarget);
                return result;
            }, () => created != null, () => created != null ? $"Duplicated {source.Title}." : (result.Note ?? "The vehicle could not be created."));

            if (created != null)
                Track(created);
            return reply;
        }

        private Dictionary<string, object> VehicleDelete(Dictionary<string, object> a)
        {
            VehicleEntity v = VehicleArg(a);
            if (v == null)
                return Reply(false, "That vehicle is no longer in the list. Press Read garage.");

            string title = v.Title;

            // A stored car was never spawned, so there is no entity to delete: the entry is removed
            // from the game's saved garage data instead.
            if (v.Stored)
            {
                string note = null;
                bool removed = false;
                Dictionary<string, object> storedReply = RunVehicle($"Delete {title}", a, new string[0], ctx =>
                {
                    removed = Garage.DeleteSaved(v, out note);
                    return new OptionResult { Written = removed ? 1 : 0, Failed = removed ? 0 : 1, Note = note };
                }, () => removed, () => removed ? $"{title} removed from the saved garage." : (note ?? "The stored car could not be removed."));

                if (removed)
                    ForgetVehicle(v);
                return storedReply;
            }

            bool deleted = false;
            Dictionary<string, object> reply = RunVehicle($"Delete {title}", a, new[] { VehicleNatives.Delete }, ctx =>
            {
                deleted = Garage.Delete(v);
                return new OptionResult { Written = deleted ? 1 : 0, Failed = deleted ? 0 : 1, Note = deleted ? $"{title} deleted" : "DELETE_VEHICLE failed" };
            }, () => deleted, () => deleted ? $"{title} deleted." : "DELETE_VEHICLE failed.");

            if (deleted)
                ForgetVehicle(v);

            return reply;
        }

        /// <summary>Drops a removed car from the cached scan and id maps, so no dead id stays addressable.</summary>
        private void ForgetVehicle(VehicleEntity v)
        {
            if (v == null)
                return;

            vehicleById.Remove(IdOfExisting(v));
            idOfVehicle.Remove(v);

            if (scan == null)
                return;

            scan.Vehicles.Remove(v);
            scan.World.Remove(v);
            foreach (List<VehicleEntity> list in scan.ByZone.Values)
                list.Remove(v);
        }

        /// <summary>Returns the cached id of a vehicle without allocating a new one.</summary>
        private int IdOfExisting(VehicleEntity v)
        {
            return idOfVehicle.TryGetValue(v, out int id) ? id : -1;
        }

        private Dictionary<string, object> PackExport(Dictionary<string, object> a)
        {
            if (scan == null)
                return Reply(false, "Press Read garage first.");

            GarageZone zone = ZoneByKey(Str(a, "zone")) ?? worldZone;
            string path = Str(a, "path");
            if (string.IsNullOrWhiteSpace(path))
                return Reply(false, "Choose a file to export to.");

            List<VehicleEntity> vehicles = scan.ForZone(zone).ToList();
            if (vehicles.Count == 0)
                return Reply(false, "There are no vehicles to export in the selected garage.");

            int count = 0;
            return RunVehicle("Export garage pack", a, VehicleNatives.Read, ctx =>
            {
                // Re-scan right before reading: cars spawn and despawn, a stale entity used to abort the pack.
                List<VehicleEntity> list = vehicles;
                try
                {
                    List<VehicleEntity> now = Garage.Scan(zones, ctx.Tick).ForZone(zone);
                    if (now.Count > 0)
                    {
                        list = now.ToList();
                        Log($"Export garage pack: re-scanned; {list.Count} live vehicle(s) in {zone.Name}.");
                    }
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception ex) { Log("Export garage pack: re-scan failed, using the last Read garage list: " + ex.Message); }

                List<VehicleSettings> settings = new List<VehicleSettings>();
                int skipped = 0;
                for (int i = 0; i < list.Count; i++)
                {
                    try
                    {
                        ctx.Tick(i, list.Count);
                        settings.Add(Garage.ReadSettings(list[i], null));
                    }
                    catch (OperationCanceledException)
                    {
                        Log($"Export garage pack: cancelled after {settings.Count} vehicle(s); writing what was read.");
                        break;
                    }
                    catch (Exception ex)
                    {
                        skipped++;
                        Log($"Export garage pack: skipped {list[i].Title}: {ex.Message}");
                    }
                }

                if (settings.Count == 0)
                    throw new InvalidOperationException("No vehicle in the selected garage could be read for export.");

                VehiclePack.Write(path, zone.Name, settings);
                count = settings.Count;
                return new OptionResult
                {
                    Written = count, Failed = skipped,
                    Note = $"Exported {count} vehicle(s) to {Path.GetFileName(path)}" + (skipped > 0 ? $" (skipped {skipped} that had despawned)" : string.Empty)
                };
            }, () => count > 0, () => count > 0 ? $"Exported {count} vehicle(s) to {Path.GetFileName(path)}." : null);
        }

        private Dictionary<string, object> PackInject(Dictionary<string, object> a)
        {
            GarageProperty explicitSaved = SavedArg(a);
            GarageZone zone = ZoneByKey(Str(a, "zone"));
            if ((zone == null || zone.IsWorld) && explicitSaved != null)
                zone = GarageZone.ForProperty(explicitSaved);
            if (zone == null || zone.IsWorld)
                return Reply(false, "Choose a garage first, or pick a saved garage in the list, before injecting a pack.");

            List<VehicleSettings> pack;
            string packGarage;
            try { pack = VehiclePack.Read(Str(a, "path"), out packGarage); }
            catch (Exception ex) { return Reply(false, "Cannot read the pack: " + ex.Message); }

            if (pack.Count == 0)
                return Reply(false, "The pack contains no vehicles.");

            List<VehicleEntity> inZone = scan?.ForZone(zone);
            GarageProperty savedTarget = SavedTargetForZone(explicitSaved, zone);

            bool storesInGarage = !string.Equals(zone.Kind, "sp", StringComparison.OrdinalIgnoreCase);
            if (storesInGarage && savedTarget == null)
                return Reply(false, $"Inject pack: could not match '{zone.Name}' to one of the game's saved garages. Press Read garage, then pick your garage in the saved-garages list so the cars are written there instead of into an unknown property.");

            int capacity = savedTarget != null ? savedTarget.Size : 0;
            if (capacity > 0 && pack.Count > capacity)
                return Reply(false, $"Inject pack: {zone.Name} fits {capacity} car(s) but the pack has {pack.Count}; nothing was changed.");

            // Resolve every model before anything is cleared, so an unknown model cannot wipe the garage.
            List<uint> hashes = new List<uint>(pack.Count);
            foreach (VehicleSettings s in pack)
            {
                uint hash = s.ModelHash;
                if (hash == 0 && VehicleCatalog.TryGetModel(s.Model, out VehicleInfo info))
                    hash = info.Hash;
                if (hash == 0)
                    return Reply(false, $"Inject pack: no vehicle hash for '{s.Model}', so nothing was changed.");
                hashes.Add(hash);
            }

            OptionResult total = new OptionResult();
            int created = 0;
            int consoleStreak = 0;
            string stopNote = null;
            List<string> failures = new List<string>();
            Dictionary<string, object> reply = RunVehicle($"Inject pack ({pack.Count} vehicles)", a, VehicleNatives.Spawn, ctx =>
            {
                int slot = 0;
                List<VehicleEntity> made = new List<VehicleEntity>();

                if (savedTarget != null)
                {
                    List<int> removedIds = new List<int>();
                    int removed = Garage.Saved.ClearProperty(savedTarget, out string clearNote, removedIds);
                    Log("Inject pack: " + clearNote + ".");
                    if (scan != null && removedIds.Count > 0)
                    {
                        HashSet<int> gone = new HashSet<int>(removedIds);
                        foreach (VehicleEntity old in scan.Vehicles.Where(v => v.Stored && gone.Contains(v.SavedId)).ToList())
                            ForgetVehicle(old);
                    }
                }

                // Live cars of the old garage go too, so they do not stay parked next to the pack.
                int removedLive = 0;
                if (inZone != null)
                    foreach (VehicleEntity v in inZone.ToList())
                        if (v != null && !v.Stored && Garage.Delete(v))
                        {
                            ForgetVehicle(v);
                            removedLive++;
                        }

                if (removedLive > 0)
                    Log($"Inject pack: deleted {removedLive} live car(s) that were in {zone.Name}.");

                for (int i = 0; i < pack.Count; i++)
                {
                    ctx.Tick(i, pack.Count);
                    total.Failed = 0;
                    total.Written = 0;
                    VehicleEntity v = Garage.Create(hashes[i], pack[i], zone, slot++, null, total, inZone, savedTarget);
                    if (v == null)
                    {
                        string reason = string.IsNullOrWhiteSpace(total.Note) ? "unknown refusal" : total.Note;
                        failures.Add($"#{i + 1} {pack[i].Model}: {reason}");
                        Log($"Inject pack: car {i + 1}/{pack.Count} ({pack[i].Model}) was refused: {reason}");

                        // Only a console that stopped answering looks like this. A garage that
                        // refuses the entry reports a reason instead, and stopping the whole pack
                        // for that would hide cars that could still be written.
                        if (!LooksLikeConsoleFailure(reason))
                        {
                            consoleStreak = 0;
                            continue;
                        }

                        // Two in a row means the console stopped answering; hammering it with the
                        // rest of the pack only wastes minutes and leaves the connection unusable.
                        if (++consoleStreak > 1)
                        {
                            stopNote = $"{created}/{pack.Count} vehicle(s) created in {zone.Name}; " +
                                       "the console stopped answering, so the pack was stopped early.";
                            Log("Inject pack: two vehicles in a row could not be created; stopping the pack early.");
                            break;
                        }
                        continue;
                    }

                    consoleStreak = 0;

                    // A garage injection has to end with the car in the garage data. If the write
                    // failed the live copy is removed too: leaving it in the world piles cars up
                    // around the player, which is what froze the console during a pack inject.
                    if (storesInGarage && !v.Stored)
                    {
                        string reason = string.IsNullOrWhiteSpace(Garage.LastStorageNote)
                            ? "the car was not stored in the saved garage" : Garage.LastStorageNote;
                        failures.Add($"#{i + 1} {pack[i].Model}: {reason}");
                        Log($"Inject pack: could not store {pack[i].Model} in {zone.Name}; the live copy was removed.");
                        Garage.Delete(v);
                        continue;
                    }

                    created++;
                    made.Add(v);
                }

                if (storesInGarage)
                    Garage.Saved.Refresh();

                foreach (VehicleEntity v in made)
                    Track(v);

                total.Written = created;
                total.Failed = failures.Count;
                string detail = failures.Count == 0
                    ? string.Empty
                    : $"; {failures.Count} failed: " + string.Join("; ", failures.Take(4)) +
                      (failures.Count > 4 ? "; ..." : string.Empty);
                total.Note = stopNote ?? $"{created}/{pack.Count} vehicle(s) created in {zone.Name}{detail}";
                return total;
            }, () => created == pack.Count, () => total.Note);

            return reply;
        }

        /// <summary>Players page: remember the roster so a copy can address a player by index.</summary>
        private Dictionary<string, object> PlayersCopy(Dictionary<string, object> a)
        {
            if (!gameReady)
                return Reply(false, "Connect to the game first.");

            int index = (int)Num(a, "player", -1);
            bool mine = Bool(a, "mine");
            SessionPlayer source = mine ? lastPlayers.FirstOrDefault(p => p.Local) : lastPlayers.FirstOrDefault(p => p.Index == index);
            if (source == null)
                return Reply(false, mine ? "The local player is not in the roster yet. Press Refresh players." : "Select a player in the list first.");
            if (!source.InVehicle || source.VehiclePointer == 0 || source.VehicleHash == 0)
                return Reply(false, $"{source.Title} is on foot, so there is no car to copy.");

            GarageProperty explicitTarget = Garage.Saved.MpsvReady ? SavedArg(a) : null;
            GarageZone explicitZone = explicitTarget != null ? GarageZone.ForProperty(explicitTarget) : null;
            GarageZone targetZone = explicitZone ?? ZoneByKey(Str(a, "zone"));
            if (targetZone == null && explicitTarget == null)
                return Reply(false, "Choose the garage that should receive the copy.");
            if (targetZone == null)
                targetZone = worldZone;
            GarageZone spawnZone = explicitZone ?? targetZone;
            string destination = explicitTarget != null ? explicitTarget.Name : targetZone.Name;
            List<string> required = VehicleNatives.Read.Concat(VehicleNatives.Spawn).Distinct().ToList();

            OptionResult result = new OptionResult();
            VehicleEntity created = null;
            string message = null;
            return RunVehicle($"Copy {source.VehicleTitle} from {source.Title} into {destination}", a, required, ctx =>
            {
                if (!Garage.Saved.Ready && !Garage.Saved.Locate())
                    throw new InvalidOperationException("the saved garages could not be read: " + (Garage.Saved.LastError ?? "not located"));
                if (!Garage.Saved.GarageVerified)
                    throw new InvalidOperationException("the garage-slot array is not confirmed on this session, so nothing was written. Press Read garage on the Vehicles page and try again.");

                GarageProperty target = explicitTarget != null ? (Garage.Saved.PropertyByIndex(explicitTarget.Index) ?? explicitTarget)
                    : targetZone.IsProperty ? Garage.Saved.PropertyByIndex(targetZone.PropertyIndex)
                    : Garage.Saved.PropertyForZone(targetZone.Name, targetZone.Key, targetZone.Capacity, null);
                if (target == null)
                    throw new InvalidOperationException($"no saved garage matched '{targetZone.Name}'. Pick the garage in the Saved list first, then copy again.");
                if (target.Free <= 0)
                    throw new InvalidOperationException($"{target.Name} has no free slot.");

                VehicleEntity from = new VehicleEntity
                {
                    Address = engine.IsPs5 ? 0UL : source.VehiclePointer,
                    Handle = engine.IsPs5 ? unchecked((int)(uint)source.VehiclePointer) : 0,
                    ModelHash = source.VehicleHash, Model = source.VehicleModel,
                    Display = source.VehicleDisplay, ClassName = source.VehicleClass
                };

                VehicleSettings s = Garage.ReadSettings(from, ctx);
                uint modelHash = s != null ? s.ModelHash : 0;
                if (modelHash == 0)
                    modelHash = source.VehicleHash;
                if (modelHash == 0)
                    throw new InvalidOperationException("the car's model could not be read.");

                s.ModelHash = modelHash;
                if (string.IsNullOrWhiteSpace(s.Model))
                    s.Model = source.VehicleModel;

                created = Garage.Create(modelHash, s, spawnZone, 0, ctx, result, null, target);
                if (created == null)
                {
                    message = result.Note ?? "the vehicle could not be created";
                    return result;
                }

                message = Garage.LastCreateStored
                    ? $"Copied {source.VehicleTitle} from {source.Title} into {target.Name}."
                    : $"Created {source.VehicleTitle} in {target.Name}, but it was not stored in the saved garage: {Garage.LastStorageNote ?? "unknown reason"}.";
                result.Written = Math.Max(1, result.Written);
                return result;
            }, () => created != null && Garage.LastCreateStored, () => message);
        }
    }
}
