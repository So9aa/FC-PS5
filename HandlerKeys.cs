namespace Arise_RTM
{
    public static class HandlerKeys
    {
        public const string StatSetInt = "stat_set_int";
        public const string StatGetInt = "stat_get_int";
        public const string StatSave = "stat_save";
        public const string StatHashForChar = "stat_hash_for_char";
        public const string StatSetBool = "stat_set_bool";
        public const string StatGetBool = "stat_get_bool";
        public const string StatSetFloat = "stat_set_float";
        public const string StatGetFloat = "stat_get_float";
        public const string StatSetString = "stat_set_string";
        public const string StatGetString = "stat_get_string";
        public const string StatSetMaskedInt = "stat_set_masked_int";
        public const string StatGetMaskedInt = "stat_get_masked_int";
        public const string PackedSetBool = "packed_set_bool";
        public const string PackedGetBool = "packed_get_bool";
        public const string PackedSetInt = "packed_set_int";
        public const string PackedGetInt = "packed_get_int";

        public const string PlayerId = "player_id";
        public const string PlayerPedId = "player_ped_id";
        public const string PlayerIsActive = "player_is_active";
        public const string PlayerGetPed = "player_get_ped";
        public const string PlayerIsPlaying = "player_is_playing";
        public const string PlayerGetName = "player_get_name";
        public const string PlayerEntityHealth = "player_entity_health";
        public const string PlayerMaxHealth = "player_max_health";
        public const string PlayerEntityCoords = "player_entity_coords";
        public const string PlayerVehiclePedIn = "player_vehicle_ped_in";
        public const string PlayerEntityModel = "player_entity_model";
        public const string PlayerVehicleClass = "player_vehicle_class";
        public const string PlayerEntityHeading = "player_entity_heading";
        public const string PlayerVehiclePedUsing = "player_vehicle_ped_using";

        public static readonly string[] Core = { StatSetInt, StatGetInt, StatSave };
    }
}
