using System;
using System.Text;

namespace Arise_RTM
{
    /// <summary>
    /// Thin wrapper over the <c>tinker_*</c> native handlers in profile.ini. Every method here maps
    /// to one raw native from the 1.57 function dump; the wrapper only converts C# values to the
    /// 8-byte argument slots the handler ABI expects (ints as u32, floats as their bit pattern,
    /// handles as u32, strings as pointers into the game scratch buffer).
    /// </summary>
    public sealed class TinkerNatives
    {
        private const int ReturnOffset = 0x600;
        private const int StringScratch = 0x700;

        private readonly StatEngine engine;

        public TinkerNatives(StatEngine engine)
        {
            this.engine = engine;
        }

        public StatEngine Engine { get { return engine; } }

        public bool Has(string name)
        {
            return engine != null && engine.IsAvailable("tinker_" + name);
        }

        public ulong Call(string name, params ulong[] args)
        {
            return engine.Call("tinker_" + name, args);
        }

        public static ulong U(int value) { return unchecked((uint)value); }
        public static ulong U(uint value) { return value; }
        public static ulong U(long value) { return unchecked((uint)value); }
        public static ulong F(float value) { return BitConverter.ToUInt32(BitConverter.GetBytes(value), 0); }
        public static ulong B(bool value) { return value ? 1UL : 0UL; }

        // ---- player / ped ---------------------------------------------------------------

        public int PlayerId() { return Has("player_id") ? (int)(uint)Call("player_id") : 0; }
        public int PlayerPedId() { return Has("player_ped_id") ? (int)(uint)Call("player_ped_id") : 0; }
        public int GetPlayerPed(int player) { return Has("get_player_ped") ? (int)(uint)Call("get_player_ped", U(player)) : 0; }

        public void SetPedCoordsKeepVehicle(int ped, float x, float y, float z)
        {
            if (ped != 0 && Has("set_ped_coords_keep_vehicle"))
                Call("set_ped_coords_keep_vehicle", U(ped), F(x), F(y), F(z));
        }

        public void SetEntityCoords(int entity, float x, float y, float z, bool alive, bool dead, bool ragdoll, bool p7)
        {
            if (entity != 0 && Has("set_entity_coords"))
                Call("set_entity_coords", U(entity), F(x), F(y), F(z), B(alive), B(dead), B(ragdoll), B(p7));
        }

        public void SetEntityHeading(int entity, float heading)
        {
            if (entity != 0 && Has("set_entity_heading"))
                Call("set_entity_heading", U(entity), F(heading));
        }

        public float GetEntityHeading(int entity)
        {
            return entity != 0 && Has("get_entity_heading")
                ? BitConverter.ToSingle(BitConverter.GetBytes((uint)Call("get_entity_heading", U(entity))), 0)
                : 0f;
        }

        public float GetEntitySpeed(int entity)
        {
            return entity != 0 && Has("get_entity_speed")
                ? BitConverter.ToSingle(BitConverter.GetBytes((uint)Call("get_entity_speed", U(entity))), 0)
                : 0f;
        }

        public bool DoesEntityExist(int entity)
        {
            return entity != 0 && Has("does_entity_exist") && (Call("does_entity_exist", U(entity)) & 0xFF) != 0;
        }

        public bool IsPedInAnyVehicle(int ped, bool atGetIn)
        {
            return ped != 0 && Has("is_ped_in_any_vehicle") && (Call("is_ped_in_any_vehicle", U(ped), B(atGetIn)) & 0xFF) != 0;
        }

        public bool IsPedSittingInAnyVehicle(int ped)
        {
            return ped != 0 && Has("is_ped_sitting_in_any_vehicle") && (Call("is_ped_sitting_in_any_vehicle", U(ped)) & 0xFF) != 0;
        }

        public int GetVehiclePedIsIn(int ped, bool lastVehicle)
        {
            return ped != 0 && Has("get_vehicle_ped_is_in")
                ? (int)(uint)Call("get_vehicle_ped_is_in", U(ped), B(lastVehicle))
                : 0;
        }

        public int GetPedInVehicleSeat(int vehicle, int seat)
        {
            return vehicle != 0 && Has("get_ped_in_vehicle_seat")
                ? (int)(uint)Call("get_ped_in_vehicle_seat", U(vehicle), U(seat), 0)
                : 0;
        }

        public void SetPedIntoVehicle(int ped, int vehicle, int seat)
        {
            if (ped != 0 && vehicle != 0 && Has("set_ped_into_vehicle"))
                Call("set_ped_into_vehicle", U(ped), U(vehicle), U(seat));
        }

        public bool IsVehicleSeatFree(int vehicle, int seat)
        {
            return vehicle != 0 && Has("is_vehicle_seat_free") && (Call("is_vehicle_seat_free", U(vehicle), U(seat)) & 0xFF) != 0;
        }

        public void DeleteEntity(int entity)
        {
            if (entity != 0 && Has("delete_entity"))
                Call("delete_entity", U(entity));
        }

        public void SetEntityAsMissionEntity(int entity, bool p2, bool p3)
        {
            if (entity != 0 && Has("set_entity_as_mission_entity"))
                Call("set_entity_as_mission_entity", U(entity), B(p2), B(p3));
        }

        public void SetPedToRagdoll(int ped, int time1, int time2, int type, bool p5, bool p6, bool p7)
        {
            if (ped != 0 && Has("set_ped_to_ragdoll"))
                Call("set_ped_to_ragdoll", U(ped), U(time1), U(time2), U(type), B(p5), B(p6), B(p7));
        }

        public void SetPedConfigFlag(int ped, int flag, bool value)
        {
            if (ped != 0 && Has("set_ped_config_flag"))
                Call("set_ped_config_flag", U(ped), U(flag), B(value));
        }

        public bool GetPedConfigFlag(int ped, int flag, bool p3)
        {
            return ped != 0 && Has("get_ped_config_flag") && (Call("get_ped_config_flag", U(ped), U(flag), B(p3)) & 0xFF) != 0;
        }

        public void ClearPedTasks(int ped)
        {
            if (ped != 0 && Has("clear_ped_tasks")) Call("clear_ped_tasks", U(ped));
        }

        public void ClearPedTasksImmediately(int ped)
        {
            if (ped != 0 && Has("clear_ped_tasks_immediately")) Call("clear_ped_tasks_immediately", U(ped));
        }

        public void SetEntityInvincible(int entity, bool value)
        {
            if (entity != 0 && Has("set_entity_invincible"))
                Call("set_entity_invincible", U(entity), B(value));
        }

        public void SetPedCanRagdoll(int ped, bool value)
        {
            if (ped != 0 && Has("set_ped_can_ragdoll"))
                Call("set_ped_can_ragdoll", U(ped), B(value));
        }

        public void SetPedInfiniteAmmo(int ped, bool value, uint weapon)
        {
            if (ped != 0 && Has("set_ped_infinite_ammo"))
                Call("set_ped_infinite_ammo", U(ped), B(value), U(weapon));
        }

        public int GetSelectedPedWeapon(int ped)
        {
            return ped != 0 && Has("get_selected_ped_weapon") ? (int)(uint)Call("get_selected_ped_weapon", U(ped)) : 0;
        }

        public void SetCurrentPedWeapon(int ped, uint weaponHash, bool equipNow)
        {
            if (ped != 0 && Has("set_current_ped_weapon"))
                Call("set_current_ped_weapon", U(ped), U(weaponHash), B(equipNow));
        }

        // ---- controls -------------------------------------------------------------------

        public bool IsControlPressed(int control)
        {
            return Has("is_control_pressed") && (Call("is_control_pressed", 0, U(control)) & 0xFF) != 0;
        }

        public bool IsControlJustPressed(int control)
        {
            return Has("is_control_just_pressed") && (Call("is_control_just_pressed", 0, U(control)) & 0xFF) != 0;
        }

        public void CellSetInput(int input)
        {
            if (Has("cell_set_input")) Call("cell_set_input", U(input));
        }

        public void CellHorizontalModeToggle(bool on)
        {
            if (Has("cell_horizontal_mode_toggle")) Call("cell_horizontal_mode_toggle", B(on));
        }

        public int GetFollowPedCamViewMode()
        {
            return Has("get_follow_ped_cam_view_mode") ? (int)(uint)Call("get_follow_ped_cam_view_mode") : 0;
        }

        public void InvalidateIdleCam()
        {
            if (Has("invalidate_idle_cam")) Call("invalidate_idle_cam");
        }

        // ---- world / graphics -----------------------------------------------------------

        public void SetArtificialLightsState(bool on)
        {
            if (Has("set_artificial_lights_state")) Call("set_artificial_lights_state", B(on));
        }

        public void SetArtificialVehicleLightsState(bool on)
        {
            if (Has("set_artificial_vehicle_lights_state")) Call("set_artificial_vehicle_lights_state", B(on));
        }

        public void SetTimecycleModifier(string modifier)
        {
            if (Has("set_timecycle_modifier"))
                Call("set_timecycle_modifier", StringPtr(modifier));
        }

        public void ClearTimecycleModifier()
        {
            if (Has("clear_timecycle_modifier")) Call("clear_timecycle_modifier");
        }

        public void SetWeatherTypeNowPersist(string weather)
        {
            if (Has("set_weather_type_now_persist"))
                Call("set_weather_type_now_persist", StringPtr(weather));
        }

        public void AddExplosion(float x, float y, float z, int type, float damage, bool audible, bool invisible, float cameraShake)
        {
            if (Has("add_explosion"))
                Call("add_explosion", F(x), F(y), F(z), U(type), F(damage), B(audible), B(invisible), F(cameraShake));
        }

        public void RequestModel(uint model)
        {
            if (Has("request_model")) Call("request_model", U(model));
        }

        public bool HasModelLoaded(uint model)
        {
            return Has("has_model_loaded") && (Call("has_model_loaded", U(model)) & 0xFF) != 0;
        }

        public void SetModelAsNoLongerNeeded(uint model)
        {
            if (Has("set_model_as_no_longer_needed")) Call("set_model_as_no_longer_needed", U(model));
        }

        public int CreateObject(uint model, float x, float y, float z, bool network, bool mission, bool door)
        {
            return Has("create_object")
                ? (int)(uint)Call("create_object", U(model), F(x), F(y), F(z), B(network), B(mission), B(door))
                : 0;
        }

        public int CreateVehicle(uint model, float x, float y, float z, float heading, bool network, bool mission, bool p7)
        {
            return Has("create_vehicle")
                ? (int)(uint)Call("create_vehicle", U(model), F(x), F(y), F(z), F(heading), B(network), B(mission), B(p7))
                : 0;
        }

        public void SetEntityVelocity(int entity, float x, float y, float z)
        {
            if (entity != 0 && Has("set_entity_velocity"))
                Call("set_entity_velocity", U(entity), F(x), F(y), F(z));
        }

        public float GetEntityHeightAboveGround(int entity)
        {
            return entity != 0 && Has("get_entity_height_above_ground")
                ? BitConverter.ToSingle(BitConverter.GetBytes((uint)Call("get_entity_height_above_ground", U(entity))), 0)
                : 0f;
        }

        public bool HasEntityCollidedWithAnything(int entity)
        {
            return entity != 0 && Has("has_entity_collided_with_anything") &&
                   (Call("has_entity_collided_with_anything", U(entity)) & 0xFF) != 0;
        }

        public bool GetEntityCoords(int entity, out float x, out float y, out float z)
        {
            x = y = z = 0f;
            if (entity == 0 || !Has("get_entity_coords"))
                return false;

            Call("get_entity_coords", U(entity));
            return ReadReturnVector3(out x, out y, out z);
        }

        public bool ReadReturnVector3(out float x, out float y, out float z)
        {
            x = y = z = 0f;
            byte[] raw = engine.ReadGameMemory(engine.NativeScratch(ReturnOffset), 12);
            if (raw == null || raw.Length < 12)
                return false;
            x = BitConverter.ToSingle(raw, 0);
            y = BitConverter.ToSingle(raw, 4);
            z = BitConverter.ToSingle(raw, 8);
            return x != 0f || y != 0f || z != 0f;
        }

        // ---- blips ----------------------------------------------------------------------

        public int GetFirstBlipInfoId(int type)
        {
            return Has("get_first_blip_info_id") ? (int)(uint)Call("get_first_blip_info_id", U(type)) : 0;
        }

        public bool DoesBlipExist(int blip)
        {
            return blip != 0 && Has("does_blip_exist") && (Call("does_blip_exist", U(blip)) & 0xFF) != 0;
        }

        public bool GetBlipInfoIdCoord(int blip, out float x, out float y, out float z)
        {
            x = y = z = 0f;
            if (blip == 0 || !Has("get_blip_info_id_coord"))
                return false;
            Call("get_blip_info_id_coord", U(blip));
            return ReadReturnVector3(out x, out y, out z);
        }

        public int GetBlipInfoIdEntityIndex(int blip)
        {
            return blip != 0 && Has("get_blip_info_id_entity_index")
                ? (int)(uint)Call("get_blip_info_id_entity_index", U(blip))
                : 0;
        }

        // ---- vehicles -------------------------------------------------------------------

        public int GetRandomVehicleInSphere(float x, float y, float z, float radius, uint model, int flags)
        {
            return Has("get_random_vehicle_in_sphere")
                ? (int)(uint)Call("get_random_vehicle_in_sphere", F(x), F(y), F(z), F(radius), U(model), U(flags))
                : 0;
        }

        public void SetVehicleUndriveable(int vehicle, bool value)
        {
            if (vehicle != 0 && Has("set_vehicle_undriveable")) Call("set_vehicle_undriveable", U(vehicle), B(value));
        }

        public void SetVehicleEngineOn(int vehicle, bool on, bool instantly, bool p4)
        {
            if (vehicle != 0 && Has("set_vehicle_engine_on"))
                Call("set_vehicle_engine_on", U(vehicle), B(on), B(instantly), B(p4));
        }

        public void SetVehicleMaxSpeed(int vehicle, float speed)
        {
            if (vehicle != 0 && Has("set_vehicle_max_speed")) Call("set_vehicle_max_speed", U(vehicle), F(speed));
        }

        public void SetVehicleCustomPrimaryColour(int vehicle, int r, int g, int b)
        {
            if (vehicle != 0 && Has("set_vehicle_custom_primary_colour"))
                Call("set_vehicle_custom_primary_colour", U(vehicle), U(r), U(g), U(b));
        }

        public void SetVehicleCustomSecondaryColour(int vehicle, int r, int g, int b)
        {
            if (vehicle != 0 && Has("set_vehicle_custom_secondary_colour"))
                Call("set_vehicle_custom_secondary_colour", U(vehicle), U(r), U(g), U(b));
        }

        public void ToggleVehicleMod(int vehicle, int mod, bool on)
        {
            if (vehicle != 0 && Has("toggle_vehicle_mod")) Call("toggle_vehicle_mod", U(vehicle), U(mod), B(on));
        }

        public void SetVehicleNeonEnabled(int vehicle, int index, bool on)
        {
            if (vehicle != 0 && Has("set_vehicle_neon_enabled"))
                Call("set_vehicle_neon_enabled", U(vehicle), U(index), B(on));
        }

        public void SetVehicleTyreSmokeColor(int vehicle, int r, int g, int b)
        {
            if (vehicle != 0 && Has("set_vehicle_tyre_smoke_color"))
                Call("set_vehicle_tyre_smoke_color", U(vehicle), U(r), U(g), U(b));
        }

        public void SetVehicleNeonColour(int vehicle, int r, int g, int b)
        {
            if (vehicle != 0 && Has("set_vehicle_neon_colour"))
                Call("set_vehicle_neon_colour", U(vehicle), U(r), U(g), U(b));
        }

        public void SetVehicleWheelType(int vehicle, int type)
        {
            if (vehicle != 0 && Has("set_vehicle_wheel_type")) Call("set_vehicle_wheel_type", U(vehicle), U(type));
        }

        public void SetVehicleXenonLightColorIndex(int vehicle, int index)
        {
            if (vehicle != 0 && Has("set_vehicle_xenon_light_color_index"))
                Call("set_vehicle_xenon_light_color_index", U(vehicle), U(index));
        }

        public void SetVehicleNumberPlateTextIndex(int vehicle, int index)
        {
            if (vehicle != 0 && Has("set_vehicle_number_plate_text_index"))
                Call("set_vehicle_number_plate_text_index", U(vehicle), U(index));
        }

        public void SetVehicleNumberPlateText(int vehicle, string text)
        {
            if (vehicle != 0 && Has("set_vehicle_number_plate_text"))
                Call("set_vehicle_number_plate_text", U(vehicle), StringPtr(text));
        }

        public void SetVehicleMod(int vehicle, int mod, int value, bool customTyres)
        {
            if (vehicle != 0 && Has("set_vehicle_mod"))
                Call("set_vehicle_mod", U(vehicle), U(mod), U(value), B(customTyres));
        }

        public void SetVehicleExtraColours(int vehicle, int pearlescent, int wheel)
        {
            if (vehicle != 0 && Has("set_vehicle_extra_colours"))
                Call("set_vehicle_extra_colours", U(vehicle), U(pearlescent), U(wheel));
        }

        public void SetVehicleModKit(int vehicle, int kit)
        {
            if (vehicle != 0 && Has("set_vehicle_mod_kit")) Call("set_vehicle_mod_kit", U(vehicle), U(kit));
        }

        public void BringVehicleToHalt(int vehicle, float distance, int duration, bool p4)
        {
            if (vehicle != 0 && Has("bring_vehicle_to_halt"))
                Call("bring_vehicle_to_halt", U(vehicle), F(distance), U(duration), B(p4));
        }

        public void SetDriveTaskDrivingStyle(int ped, int style)
        {
            if (ped != 0 && Has("set_drive_task_driving_style"))
                Call("set_drive_task_driving_style", U(ped), U(style));
        }

        public void TaskVehicleDriveToCoord(int ped, int vehicle, float x, float y, float z, float speed,
            int p7, int p8, int drivingStyle, float p10, int p11)
        {
            if (ped != 0 && vehicle != 0 && Has("task_vehicle_drive_to_coord"))
                Call("task_vehicle_drive_to_coord", U(ped), U(vehicle), F(x), F(y), F(z), F(speed),
                    U(p7), U(p8), U(drivingStyle), F(p10), U(p11));
        }

        public void TaskVehicleDriveWander(int ped, int vehicle, float speed, int drivingStyle)
        {
            if (ped != 0 && vehicle != 0 && Has("task_vehicle_drive_wander"))
                Call("task_vehicle_drive_wander", U(ped), U(vehicle), F(speed), U(drivingStyle));
        }

        public bool IsVehicleStoppedAtTrafficLights(int vehicle)
        {
            return vehicle != 0 && Has("is_vehicle_stopped_at_traffic_lights") &&
                   (Call("is_vehicle_stopped_at_traffic_lights", U(vehicle)) & 0xFF) != 0;
        }

        // ---- particles ------------------------------------------------------------------

        public void RequestNamedPtfxAsset(string asset)
        {
            if (Has("request_named_ptfx_asset"))
                Call("request_named_ptfx_asset", StringPtr(asset));
        }

        public void UseParticleFxAsset(string asset)
        {
            if (Has("use_particle_fx_asset"))
                Call("use_particle_fx_asset", StringPtr(asset));
        }

        public void RemovePtfxAsset()
        {
            if (Has("remove_ptfx_asset")) Call("remove_ptfx_asset");
        }

        public void StartNetworkedParticleFxNonLoopedOnPedBone(string effect, int ped, float x, float y, float z,
            float rx, float ry, float rz, int bone, float scale, bool p11, bool p12, bool p13)
        {
            if (ped != 0 && Has("start_networked_particle_fx_non_looped_on_ped_bone"))
                Call("start_networked_particle_fx_non_looped_on_ped_bone", StringPtr(effect), U(ped),
                    F(x), F(y), F(z), F(rx), F(ry), F(rz), U(bone), F(scale), B(p11), B(p12), B(p13));
        }

        public void StartParticleFxNonLoopedOnPedBone(string effect, int ped, float x, float y, float z,
            float rx, float ry, float rz, int bone, float scale, bool p11, bool p12, bool p13)
        {
            if (ped != 0 && Has("start_particle_fx_non_looped_on_ped_bone"))
                Call("start_particle_fx_non_looped_on_ped_bone", StringPtr(effect), U(ped),
                    F(x), F(y), F(z), F(rx), F(ry), F(rz), U(bone), F(scale), B(p11), B(p12), B(p13));
        }

        // ---- scripts / misc -------------------------------------------------------------

        public int GetGameTimer()
        {
            return Has("get_game_timer") ? (int)(uint)Call("get_game_timer") : Environment.TickCount;
        }

        public void StartNewScript(string name, int stack)
        {
            if (Has("start_new_script"))
                Call("start_new_script", StringPtr(name), U(stack));
        }

        public bool HasScriptLoaded(string name)
        {
            return Has("has_script_loaded") && (Call("has_script_loaded", StringPtr(name)) & 0xFF) != 0;
        }

        public void RequestScript(string name)
        {
            if (Has("request_script")) Call("request_script", StringPtr(name));
        }

        public void SetScriptAsNoLongerNeeded(string name)
        {
            if (Has("set_script_as_no_longer_needed")) Call("set_script_as_no_longer_needed", StringPtr(name));
        }

        public bool IsScriptActive(string name)
        {
            if (!Has("get_number_of_threads_running_the_script_with_this_hash"))
                return false;
            return (int)(uint)Call("get_number_of_threads_running_the_script_with_this_hash", U(Joaat(name))) > 0;
        }

        public void TerminateAllScripts(string name)
        {
            if (Has("terminate_all_scripts_with_this_name")) Call("terminate_all_scripts_with_this_name", StringPtr(name));
        }

        private static uint Joaat(string text)
        {
            uint hash = 0;
            foreach (char raw in text)
            {
                char c = char.ToLowerInvariant(raw);
                hash += c;
                hash += hash << 10;
                hash ^= hash >> 6;
            }
            hash += hash << 3;
            hash ^= hash >> 11;
            hash += hash << 15;
            return hash;
        }

        public bool NetworkIsSessionActive()
        {
            return Has("network_is_session_active") && (Call("network_is_session_active") & 0xFF) != 0;
        }

        public bool NetworkIsInSession()
        {
            return Has("network_is_in_session") && (Call("network_is_in_session") & 0xFF) != 0;
        }

        public int GetNumberOfPlayers()
        {
            return Has("get_number_of_players") ? (int)(uint)Call("get_number_of_players") : 0;
        }

        public void GiveAchievementToPlayer(int achievement)
        {
            if (Has("give_achievement_to_player")) Call("give_achievement_to_player", U(achievement));
        }

        public bool HasAchievementBeenPassed(int achievement)
        {
            return Has("has_achievement_been_passed") &&
                   (Call("has_achievement_been_passed", U(achievement)) & 0xFF) != 0;
        }

        public ulong StringPtr(string text)
        {
            return engine.WriteScratchString(text ?? string.Empty, StringScratch);
        }
    }
}
