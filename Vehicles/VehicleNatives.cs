namespace Arise_RTM
{
    /// <summary>
    /// Profile keys for the vehicle natives used by the garage editor. Every key here is a raw native
    /// (void f(NativeArg_s*)) taken from the 1.57 function dump; see profile.ini.
    /// </summary>
    public static class VehicleNatives
    {
        public const string Create = "vehicle_create";
        public const string Delete = "vehicle_delete";
        public const string SetMissionEntity = "vehicle_set_mission";
        public const string SetOnGround = "vehicle_set_ground";

        public const string SetPlate = "vehicle_set_plate";
        public const string GetPlate = "vehicle_get_plate";
        public const string SetPlateIndex = "vehicle_set_plate_index";
        public const string GetPlateIndex = "vehicle_get_plate_index";

        public const string SetColours = "vehicle_set_colours";
        public const string GetColours = "vehicle_get_colours";
        public const string SetExtraColours = "vehicle_set_extra_colours";
        public const string GetExtraColours = "vehicle_get_extra_colours";
        public const string SetExtraColour5 = "vehicle_set_extra_colour_5";
        public const string GetExtraColour5 = "vehicle_get_extra_colour_5";
        public const string SetExtraColour6 = "vehicle_set_extra_colour_6";
        public const string GetExtraColour6 = "vehicle_get_extra_colour_6";

        public const string SetCustomPrimary = "vehicle_set_custom_primary";
        public const string GetCustomPrimary = "vehicle_get_custom_primary";
        public const string ClearCustomPrimary = "vehicle_clear_custom_primary";
        public const string SetCustomSecondary = "vehicle_set_custom_secondary";
        public const string GetCustomSecondary = "vehicle_get_custom_secondary";
        public const string ClearCustomSecondary = "vehicle_clear_custom_secondary";

        public const string SetSmoke = "vehicle_set_smoke";
        public const string GetSmoke = "vehicle_get_smoke";

        public const string SetWindowTint = "vehicle_set_window_tint";
        public const string GetWindowTint = "vehicle_get_window_tint";
        public const string SetWheelType = "vehicle_set_wheel_type";
        public const string GetWheelType = "vehicle_get_wheel_type";

        public const string SetMod = "vehicle_set_mod";
        public const string GetMod = "vehicle_get_mod";
        public const string SetModKit = "vehicle_set_mod_kit";
        public const string GetModKit = "vehicle_get_mod_kit";

        public const string SetLivery = "vehicle_set_livery";
        public const string GetLivery = "vehicle_get_livery";
        public const string SetXenonColour = "vehicle_set_xenon_colour";
        public const string GetXenonColour = "vehicle_get_xenon_colour";

        // Toggle slots (turbo / tyre smoke / xenon) go through TOGGLE_VEHICLE_MOD; the rest of the
        // 49 mod slots use SET_VEHICLE_MOD.
        public const string ToggleMod = "vehicle_toggle_mod";
        public const string RemoveMod = "vehicle_remove_mod";

        // Neon kit: four lights (left/right/front/back) and one shared colour.
        public const string SetNeonEnabled = "vehicle_set_neon_enabled";
        public const string SetNeonColour = "vehicle_set_neon_colour";

        // Bulletproof tyres.
        public const string SetTyresCanBurst = "vehicle_set_tyres_can_burst";

        // Light states. These are one-shot overrides, not garage options. The profile keys carry
        // the tinker_ prefix, so the preflight only checks that the address is mapped.
        public const string SetBrakeLights = "tinker_set_vehicle_brake_lights";
        public const string SetIndicatorLights = "tinker_set_vehicle_indicator_lights";
        public const string SetHandbrake = "tinker_set_vehicle_handbrake";
        public const string SetLights = "tinker_set_vehicle_lights";
        public const string SetFullBeam = "tinker_set_vehicle_fullbeam";

        public const string GetModel = "vehicle_get_model";
        public const string GetEntityType = "vehicle_get_type";
        public const string DoesEntityExist = "vehicle_does_exist";
        public const string GetNumMods = "vehicle_get_num_mods";
        public const string GetAllVehicles = "vehicle_get_all_vehicles";
        public const string GetEntityCoords = "tinker_get_entity_coords";

        // Model streaming: CREATE_VEHICLE returns 0 for a model that is not streamed in, so the
        // model has to be requested and confirmed loaded before a spawn.
        public const string RequestModel = "vehicle_request_model";
        public const string HasModelLoaded = "vehicle_has_model";
        public const string ReleaseModel = "vehicle_release_model";
        public const string IsModelValid = "vehicle_is_model_valid";
        public const string IsModelInCdImage = "vehicle_is_model_in_cdimage";

        // Garage ownership flags used after a spawn so the created vehicle is treated as owned
        // and is allowed to be stored in the garage.
        public const string SetOwned = "vehicle_set_owned";
        public const string CanSaveInGarage = "vehicle_can_save";
        public const string SetFixed = "vehicle_set_fixed";
        public const string SetDirt = "vehicle_set_dirt";

        /// <summary>Every vehicle handler the editor may use.</summary>
        public static readonly string[] All =
        {
            Create, Delete, SetMissionEntity, SetOnGround,
            SetPlate, GetPlate, SetPlateIndex, GetPlateIndex,
            SetColours, GetColours, SetExtraColours, GetExtraColours,
            SetExtraColour5, GetExtraColour5, SetExtraColour6, GetExtraColour6,
            SetCustomPrimary, GetCustomPrimary, ClearCustomPrimary, SetCustomSecondary, GetCustomSecondary, ClearCustomSecondary,
            SetSmoke, GetSmoke, SetWindowTint, GetWindowTint,
            SetWheelType, GetWheelType, SetMod, GetMod, SetModKit, GetModKit,
            SetLivery, GetLivery, SetXenonColour, GetXenonColour,
            ToggleMod, RemoveMod, SetNeonEnabled, SetNeonColour, SetTyresCanBurst,
            SetBrakeLights, SetIndicatorLights, SetHandbrake, SetLights, SetFullBeam,
            GetModel, GetEntityType, DoesEntityExist, GetNumMods,
            RequestModel, HasModelLoaded, ReleaseModel, IsModelValid, IsModelInCdImage,
            SetOwned, CanSaveInGarage, SetFixed, SetDirt
        };

        /// <summary>Handlers needed to read a vehicle back into the editor.</summary>
        public static readonly string[] Read =
        {
            GetPlate, GetPlateIndex, GetColours, GetExtraColours,
            GetExtraColour5, GetExtraColour6, GetCustomPrimary, GetCustomSecondary,
            GetSmoke, GetWindowTint, GetWheelType, GetMod, GetModKit,
            GetLivery, GetXenonColour, DoesEntityExist, GetEntityType
        };

        /// <summary>Handlers needed to create, edit or delete a vehicle.</summary>
        public static readonly string[] Write =
        {
            Create, Delete, SetMissionEntity, SetOnGround,
            SetPlate, SetPlateIndex, SetColours, GetColours, SetExtraColours,
            SetExtraColour5, SetExtraColour6, SetCustomPrimary, ClearCustomPrimary, SetCustomSecondary, ClearCustomSecondary,
            SetSmoke, SetWindowTint, SetWheelType, SetMod, SetModKit,
            ToggleMod, RemoveMod, SetNeonEnabled, SetNeonColour, SetTyresCanBurst,
            SetLivery, SetXenonColour, DoesEntityExist, GetEntityType, GetNumMods,
            RequestModel, HasModelLoaded, ReleaseModel, IsModelValid, IsModelInCdImage,
            SetOwned, CanSaveInGarage, SetFixed, SetDirt
        };

        /// <summary>Handlers needed to edit an existing vehicle (no spawn or delete).</summary>
        public static readonly string[] Edit =
        {
            SetPlate, SetPlateIndex, SetColours, GetColours, SetExtraColours,
            SetExtraColour5, SetExtraColour6, SetCustomPrimary, ClearCustomPrimary, SetCustomSecondary, ClearCustomSecondary,
            SetSmoke, SetWindowTint, SetWheelType, SetMod, SetModKit,
            SetLivery, SetXenonColour, SetBrakeLights, SetIndicatorLights, SetHandbrake, SetLights, SetFullBeam,
            DoesEntityExist, GetEntityType, GetNumMods
        };

        /// <summary>Handlers needed to spawn a vehicle.</summary>
        public static readonly string[] Spawn =
        {
            Create, SetMissionEntity, SetOnGround,
            SetPlate, SetPlateIndex, SetColours, GetColours, SetExtraColours,
            SetExtraColour5, SetExtraColour6, SetCustomPrimary, ClearCustomPrimary, SetCustomSecondary, ClearCustomSecondary,
            SetSmoke, SetWindowTint, SetWheelType, SetMod, SetModKit,
            ToggleMod, RemoveMod, SetNeonEnabled, SetNeonColour, SetTyresCanBurst,
            SetBrakeLights, SetIndicatorLights, SetHandbrake, SetLights, SetFullBeam,
            SetLivery, SetXenonColour, DoesEntityExist, GetEntityType, GetNumMods,
            RequestModel, HasModelLoaded, ReleaseModel, IsModelValid, IsModelInCdImage,
            SetOwned, CanSaveInGarage, SetFixed, SetDirt
        };

        /// <summary>Read-only scan: the vehicle pool is read through memory, so no native is required.</summary>
        public static readonly string[] Scan = new string[0];
    }
}
