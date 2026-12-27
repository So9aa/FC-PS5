using System;
using System.Collections.Generic;
using System.Linq;

namespace Arise_RTM
{
    /// <summary>A live vehicle found in the game's vehicle pool.</summary>
    public sealed class VehicleEntity
    {
        public ulong Address;
        public uint ModelHash;
        public string Model = string.Empty;
        public string Display = string.Empty;
        public string ClassName = string.Empty;
        public float X, Y, Z;
        public float Distance;
        public float PlayerDistance;
        public int Handle;
        public GarageZone Zone;

        // Cars that are stored in a garage but not spawned in the world. They come from the
        // game's own personal-vehicle (MPSV) data, which is the only reliable source while an
        // apartment or garage interior is loaded without its cars.
        public bool Stored;
        public int SavedId = -1;
        public string Plate = string.Empty;
        public string Garage = string.Empty;
        public int Slot;
        public VehicleSettings Settings;

        public string Title
        {
            get
            {
                if (!string.IsNullOrWhiteSpace(Display))
                    return Display;
                if (!string.IsNullOrWhiteSpace(Model))
                    return Model;
                return "Unknown vehicle";
            }
        }

        public override string ToString()
        {
            return Title;
        }
    }

    /// <summary>Everything the editor can read from, or write to, one vehicle.</summary>
    public sealed class VehicleSettings
    {
        public string Model = string.Empty;
        public uint ModelHash;

        public string Plate = string.Empty;
        public int PlateIndex;

        public int Primary;
        public int Secondary;
        public int Pearlescent;
        public int WheelColor;
        public int Interior;
        public int Dashboard;

        public bool UseCustomPrimary;
        public int CustomPrimaryR, CustomPrimaryG, CustomPrimaryB;
        public bool UseCustomSecondary;
        public int CustomSecondaryR, CustomSecondaryG, CustomSecondaryB;

        public int SmokeR, SmokeG, SmokeB;

        public int WheelType;
        public int FrontWheels = -1;
        public int RearWheels = -1;
        public int WindowTint;
        public int Livery = -1;
        public int ModKit;
        public bool WriteModKit;
        public int XenonColor = -1;

        public int Engine = -1;
        public int Brakes = -1;
        public int Transmission = -1;
        public int Suspension = -1;
        public int Armor = -1;
        public bool Turbo;
        public bool Xenon;

        /// <summary>Tyre smoke on/off (toggle mod 20). The colour is SmokeR/G/B.</summary>
        public bool TyreSmoke;

        /// <summary>Custom tyre lettering (the 4th SET_VEHICLE_MOD argument).</summary>
        public bool CustomTyres;

        /// <summary>Tyres that cannot be shot out. -1 = leave the car alone, 0 = normal, 1 = bulletproof.</summary>
        public int BulletproofTyres = -1;

        // Transient light states, not saved in a garage or a pack: -1 leaves the car alone,
        // 0 forces the light off, 1 forces it on. Lights is the SET_VEHICLE_LIGHTS state
        // (-1 leave, 0 normal, 1 forced off, 2 forced on).
        public int BrakeLights = -1;
        public int IndicatorLights = -1;
        public int Handbrake = -1;
        public int Lights = -1;
        public int FullBeam = -1;

        /// <summary>Neon kit colour and the four individual lights: left, right, front, back.</summary>
        public int NeonR, NeonG, NeonB;
        public bool[] NeonOn = new bool[NeonLightCount];

        /// <summary>True when the neon kit values above were set by the editor and should be written.</summary>
        public bool WriteNeon;

        public const int ModSlots = 49;          // every LSC mod slot: 0-48
        public const int ModToggleTurbo = 18;    // toggle slots (0/1, TOGGLE_VEHICLE_MOD)
        public const int ModToggleTyreSmoke = 20;
        public const int ModToggleXenon = 22;
        public const int ModFrontWheels = 23;
        public const int ModRearWheels = 24;
        public const int NeonLightCount = 4;

        /// <summary>
        /// The whole mod table (49 slots, index = LSC category). null on settings built by hand, such
        /// as packs written by older builds or the WinForms editor, which only carry the named
        /// performance fields; EffectiveMods() maps those into the table in that case.
        /// </summary>
        public int[] Mods;

        /// <summary>Option count per slot from GET_NUM_VEHICLE_MODS. Read-only helper for the editor UI.</summary>
        public int[] ModCounts;

        public bool NeonEnabled
        {
            get
            {
                if (NeonOn == null)
                    return false;
                for (int i = 0; i < NeonOn.Length; i++)
                    if (NeonOn[i])
                        return true;
                return false;
            }
        }

        /// <summary>The full 49-slot mod table, with the named fields folded in when no table was read.</summary>
        public int[] EffectiveMods()
        {
            int[] mods = new int[ModSlots];
            if (Mods != null)
            {
                Array.Copy(Mods, mods, Math.Min(ModSlots, Mods.Length));
                return mods;
            }

            mods[ModToggleTurbo] = Turbo ? 1 : 0;
            mods[ModToggleTyreSmoke] = TyreSmoke ? 1 : 0;
            mods[ModToggleXenon] = Xenon ? 1 : 0;
            mods[11] = Engine >= 0 ? Engine : 0;
            mods[12] = Brakes >= 0 ? Brakes : 0;
            mods[13] = Transmission >= 0 ? Transmission : 0;
            mods[15] = Suspension >= 0 ? Suspension : 0;
            mods[16] = Armor >= 0 ? Armor : 0;
            mods[ModFrontWheels] = FrontWheels >= 0 ? FrontWheels : 0;
            mods[ModRearWheels] = RearWheels >= 0 ? RearWheels : 0;
            return mods;
        }

        /// <summary>Stores a 49-slot mod table and refreshes the named fields that mirror it.</summary>
        public void SetMods(int[] mods)
        {
            Mods = new int[ModSlots];
            if (mods != null)
                Array.Copy(mods, Mods, Math.Min(ModSlots, mods.Length));

            Turbo = Mods[ModToggleTurbo] > 0;
            TyreSmoke = Mods[ModToggleTyreSmoke] > 0;
            Xenon = Mods[ModToggleXenon] > 0;
            Engine = Mods[11];
            Brakes = Mods[12];
            Transmission = Mods[13];
            Suspension = Mods[15];
            Armor = Mods[16];
            FrontWheels = Mods[ModFrontWheels];
            RearWheels = Mods[ModRearWheels];
        }

        /// <summary>Option count for one slot, or -1 when the game did not report one.</summary>
        public int ModCount(int slot)
        {
            if (ModCounts == null || slot < 0 || slot >= ModCounts.Length)
                return -1;
            return ModCounts[slot];
        }

        public VehicleSettings Clone()
        {
            VehicleSettings copy = (VehicleSettings)MemberwiseClone();
            if (Mods != null)
                copy.Mods = (int[])Mods.Clone();
            if (ModCounts != null)
                copy.ModCounts = (int[])ModCounts.Clone();
            if (NeonOn != null)
                copy.NeonOn = (bool[])NeonOn.Clone();
            return copy;
        }
    }

    /// <summary>The result of one vehicle-pool scan, grouped by garage zone.</summary>
    public sealed class GarageScan
    {
        public readonly List<VehicleEntity> Vehicles = new List<VehicleEntity>();
        public readonly Dictionary<string, List<VehicleEntity>> ByZone =
            new Dictionary<string, List<VehicleEntity>>(StringComparer.OrdinalIgnoreCase);
        public readonly List<VehicleEntity> World = new List<VehicleEntity>();
        public int PoolEntries;

        /// <summary>Garage the player is standing in when the pool was scanned, if any.</summary>
        public GarageZone CurrentZone;

        /// <summary>
        /// Virtual zone listing every car the game has saved in a garage. It does not depend on
        /// the player being inside an interior or on the live vehicle pool, so it is always a
        /// complete, stable view of the stored cars.
        /// </summary>
        public GarageZone SavedZone;

        /// <summary>Virtual zone with every live vehicle the pool contains, whatever garage it is in.</summary>
        public GarageZone AllLiveZone;

        /// <summary>Virtual zone with every live vehicle around the player inside the current interior.</summary>
        public GarageZone CurrentAllZone;

        public int ZoneVehicleCount => ByZone
            .Where(pair => !GarageZone.IsVirtualKey(pair.Key) &&
                           !GarageZone.IsPropertyKey(pair.Key))
            .Sum(pair => pair.Value.Count);

        /// <summary>True for a view of one of the game's saved garages (identified by name).</summary>
        public bool IsPropertyView(GarageZone zone)
        {
            return zone != null && (zone.IsProperty || GarageZone.IsPropertyKey(zone.Key));
        }

        public List<VehicleEntity> ForZone(GarageZone zone)
        {
            if (zone == null)
                return World;

            if (zone.IsWorld)
                return World;

            List<VehicleEntity> list;
            return ByZone.TryGetValue(zone.Key, out list) ? list : new List<VehicleEntity>();
        }

        public int CountFor(GarageZone zone)
        {
            return ForZone(zone).Count;
        }
    }
}
