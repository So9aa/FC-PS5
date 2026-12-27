// Pages, state and the bridge to the C# core. All PS4 / stat work happens in the core process; this file is UI only.
#include "app.h"
#include "core_client.h"
#include "ui.h"
#include "banner_export.h"
#define WIN32_LEAN_AND_MEAN
#include <windows.h>
#include <commdlg.h>
#include <shellapi.h>
#include <d3d11.h>
#include <cstdio>
#include <cstdlib>
#include <cstring>
#include <deque>
#include <functional>
#include <memory>
#include <unordered_map>

namespace
{
    // ------------------------------------------------------------------------------------------------
    // Small utilities
    // ------------------------------------------------------------------------------------------------
    std::string ExeDir()
    {
        char path[MAX_PATH];
        GetModuleFileNameA(nullptr, path, MAX_PATH);
        std::string p = path;
        return p.substr(0, p.find_last_of("\\/"));
    }

    std::string ReadFile(const std::string& path)
    {
        FILE* f = fopen(path.c_str(), "rb");
        if (!f) return {};
        std::string s;
        char buf[65536];
        size_t n;
        while ((n = fread(buf, 1, sizeof buf, f)) > 0) s.append(buf, n);
        fclose(f);
        if (s.size() >= 3 && (unsigned char)s[0] == 0xEF && (unsigned char)s[1] == 0xBB && (unsigned char)s[2] == 0xBF) s.erase(0, 3);
        return s;
    }

    bool WriteFile(const std::string& path, const std::string& data)
    {
        FILE* f = fopen(path.c_str(), "wb");
        if (!f) return false;
        fwrite(data.data(), 1, data.size(), f);
        fclose(f);
        return true;
    }

    bool FileExists(const std::string& p) { return GetFileAttributesA(p.c_str()) != INVALID_FILE_ATTRIBUTES; }

    std::string Lower(std::string s) { for (char& c : s) c = (char)tolower((unsigned char)c); return s; }

    std::vector<std::string> SplitLines(const std::string& text)
    {
        std::vector<std::string> out;
        size_t i = 0;
        while (i <= text.size())
        {
            size_t e = text.find('\n', i);
            if (e == std::string::npos) e = text.size();
            std::string line = text.substr(i, e - i);
            if (!line.empty() && line.back() == '\r') line.pop_back();
            out.push_back(line);
            i = e + 1;
        }
        return out;
    }

    std::string Trim(const std::string& s)
    {
        size_t a = s.find_first_not_of(" \t"), b = s.find_last_not_of(" \t");
        return a == std::string::npos ? std::string() : s.substr(a, b - a + 1);
    }

    std::string BrowseFile(const char* title, const char* filter)
    {
        char file[MAX_PATH] = {};
        OPENFILENAMEA ofn = {};
        ofn.lStructSize = sizeof ofn;
        ofn.hwndOwner = GetActiveWindow();
        ofn.lpstrFilter = filter;
        ofn.lpstrFile = file;
        ofn.nMaxFile = MAX_PATH;
        ofn.lpstrTitle = title;
        ofn.Flags = OFN_FILEMUSTEXIST | OFN_PATHMUSTEXIST | OFN_NOCHANGEDIR;
        return GetOpenFileNameA(&ofn) ? std::string(file) : std::string();
    }

    std::string BrowseSave(const char* title, const char* filter, const char* defName, const char* defExt)
    {
        char file[MAX_PATH] = {};
        snprintf(file, sizeof file, "%s", defName);
        OPENFILENAMEA ofn = {};
        ofn.lStructSize = sizeof ofn;
        ofn.hwndOwner = GetActiveWindow();
        ofn.lpstrFilter = filter;
        ofn.lpstrFile = file;
        ofn.nMaxFile = MAX_PATH;
        ofn.lpstrTitle = title;
        ofn.lpstrDefExt = defExt;
        ofn.Flags = OFN_OVERWRITEPROMPT | OFN_PATHMUSTEXIST | OFN_NOCHANGEDIR;
        return GetSaveFileNameA(&ofn) ? std::string(file) : std::string();
    }

    void OpenUrl(const char* url) { ShellExecuteA(nullptr, "open", url, nullptr, nullptr, SW_SHOWNORMAL); }

    void SetBuf(char* buf, size_t size, const std::string& s) { snprintf(buf, size, "%s", s.c_str()); }

    // ------------------------------------------------------------------------------------------------
    // State
    // ------------------------------------------------------------------------------------------------
    struct CoreState
    {
        bool ps4 = false, game = false, busy = false;
        std::string title, fw = "N/D", titleId = "N/D", patch = "N/D", preflight = "Preflight not run";
        int pid = -1;
    };

    struct Toast { std::string text; ImVec4 col; double t0; };

    struct Part { const char* key; const char* label; };
    const Part kParts[16] = {
        { "Mask", "Mask" }, { "Hair", "Hair" }, { "Gloves", "Gloves / torso" }, { "Legs", "Legs" }, { "Bag", "Bag" }, { "Shoes", "Shoes" },
        { "Misc", "Accessories" }, { "Undershirt", "Undershirt" }, { "Armor", "Armor" }, { "Decals", "Decals" }, { "Top", "Top" },
        { "Hat", "Hat" }, { "Glasses", "Glasses" }, { "Earring", "Earrings" }, { "Watches", "Watches" }, { "Bracelets", "Bracelets" },
    };

    struct DataRow { std::string name, display, hash, extra; std::string hay; };
    struct DataSet { std::string label, file; std::vector<DataRow> rows; bool loaded = false; std::string error; };

    struct PlayerRow { int index; std::string name, vehicle; bool local; float health, maxHealth, distance; };

    struct Options
    {
        int slot = -1;
        bool save = true, verify = false, confirm = true, turbo = true;
        bool showLog = true;
        bool banner = false;   // header banner download/apply and banner page are opt-in
    };

    CoreClient core;
    CoreState st;
    Options opt;
    std::string coreError;
    bool coreDead = false;
    bool demo = false;   // --demo: fake data for looking at the layout without a console

    char ipBuf[64] = "";
    int payloadPort = 744, ftpPort = 2121;

    std::deque<std::string> logLines;
    std::unordered_map<int, std::function<void(const Json&)>> pending;
    std::vector<Toast> toasts;
    std::string lastMsg = "Idle";
    bool lastOk = true;
    int progDone = 0, progTotal = 0;

    // Confirm dialog
    struct Confirm { bool open = false, request = false; std::string title, body; std::function<void()> go; } confirm;

    // Quick actions
    double kdRatio = 5.0;
    int kdKills = 100000, kdDeaths = 20000;

    // Outfits
    std::vector<std::string> outNames;
    int outSel = -1;
    int outParts[32] = {};
    char outName[64] = "";
    char importBuf[6000] = "";
    char importPath[260] = "";

    // Outfit backups: one .json file with every slot (export / import), driven by request callbacks.
    struct OutfitJob { bool active = false; int done = 0, total = 0; bool ok = true; std::string note; };
    OutfitJob outExp, outImp;
    char outfitJsonPath[260] = "";
    bool outfitSkipEmpty = true;

    // Properties (memory-based, like the vehicles feature; ground truth in Core/CoreProperties.cs)
    struct PropRow { std::string family, label; int id = 0, value = 0, id2 = 0, lo = 1, hi = 85; bool ok = false; bool idValid = true; std::vector<int> ids; std::vector<int> upgrades; std::vector<std::string> editNames; };
    std::vector<PropRow> propRows;
    int propRowSel = 0;           // highlighted family row in the ownership list
    int propId = 1;               // property id chosen for unlock / clear
    int propSlotDone = -100;      // slot the ownership rows were read for
    int propActive = -1;          // character the game is playing (0/1), -1 unknown
    double propRefreshAt = 0;     // delayed re-read so the session mirror can catch up
    std::string propSession;      // composed session-mirror line
    int propSec = 0;              // 0 = Ownership, 1 = Unlock all, 2 = Dump
    bool propUnlockAllMax = true; // "unlock all properties" also maxes the upgrades
    bool propEdits = true;        // Ownership-tab unlock also writes the decor/name/upgrade edits
    std::string propLast;         // read-back line of the last property write
    bool propLastOk = true;
    std::string propDump;         // full property stat index dump (prop_dump)
    std::string propDumpHead;     // one-line summary of the dump
    bool propDumpTable = false;   // the core located the live stat table
    std::string propDumpPath;     // where the dump was saved

    // Stats
    char statName[100] = "CHAR_ABILITY_1_UNLCK";
    char statValue[40] = "-1";
    int statScope = 0, statKind = 0;
    char packedIndex[16] = "1234";
    char packedValue[16] = "1";
    int packedKind = 0;
    char statListPath[260] = "";
    std::string statListInfo;
    std::string statListText;
    std::string readResult;   // packed read
    std::string readStat;     // single stat read (kept separate so Read and Packed don't overwrite each other)

    // Tinker (TinkerScripts port; descriptors come from the core's tinker_catalog)
    struct TinkerFeat
    {
        std::string id, cat, group, label, hint, kind, text;
        std::vector<std::string> options;
        bool on = false;
        int value = 0, min = 0, max = 100;
        char buf[128] = {};
    };
    std::vector<TinkerFeat> tinkerFeats;
    std::vector<std::string> tinkerCats;
    int tinkerCat = 0;
    bool tinkerLoaded = false, tinkerLoading = false;
    double tinkerNextTick = 0;
    std::string tinkerHover, tinkerHoverHint;

    // Unlocker (embedded Lua)
    struct UnlockerState { int i = 0, b = 0, pb = 0, pi = 0, total = 0; bool wInt = true, wBool = true, wPBool = true, wPInt = true; std::vector<std::string> notes; } unl;

    // Players
    std::vector<PlayerRow> players;
    bool playersAuto = false;
    double playersNext = 0;
    int playersInFlight = 0;     // request id of the roster read waiting for its reply (0 = none)
    int playersGeneration = 0;   // bumped on dead/reset so late roster replies are dropped
    std::string copyInfo;
    bool copyOk = true;
    double zonesNext = 0;
    char playerNameBuf[32] = "";
    bool playerNameCopies = true;


    // Vehicles / garages (shared with the Players "copy car" panel)
    struct ZoneRow { std::string key, name; int count = 0; bool world = false; };
    struct SavedRow { int index = 0; std::string name; int free = 0; int used = 0; int size = 0; };
    struct VehRow { int id = 0; std::string title, cls, tip; float dist = -1.f; bool stored = false; };
    struct Fld { const char* key; const char* label; int lo, hi, def; };
    std::vector<ZoneRow> gZones;
    std::vector<SavedRow> gSaved;
    std::vector<VehRow> gVehs;
    std::string zoneSel = "world", gInfo = "Connect to the game, then press Read garage.", gSavedInfo, gCatalog;
    int savedSel = -1, vehSel = -1;   // savedSel -1 = auto-match the garage
    int pGarageSel = -1;              // saved-garage index picked on the Players page
    bool showAllZones = false;
    int vehSection = 0;
    int editorVehId = -1;        // vehicle id whose settings the editor currently holds (-1 = none)
    char modelSearch[48] = "";
    std::string modelSel = "";   // empty until a catalog row is picked
    char plateBuf[16] = "";      // Editor tab plate
    char createPlate[16] = "";   // Create tab plate (kept separate so the two tabs stay independent)
    int wheelType = 0, windowTint = 0;
    bool vbCustomPrimary = false, vbCustomSecondary = false, vbTurbo = false, vbXenon = false, vbWriteKit = false;
    // Lights, tyres and the full LSC mod table.
    int modVal[49] = {};        // index per LSC slot (-1 = remove the mod)
    int modCounts[49] = {};     // options per slot from the read reply (0 = the car has no such slot)
    bool vbTyreSmoke = false, vbCustomTyres = false, vbWriteNeon = false;
    int bulletproofTyres = -1;  // -1 leave the car alone, 0 normal tyres, 1 bulletproof
    int vbBrakeLights = -1, vbIndicators = -1, vbHandbrake = -1, vbLights = -1, vbFullBeam = -1;  // light overrides (-1 leave)
    bool vbNeon[4] = { false, false, false, false };   // left, right, front, back
    int neonR = 255, neonG = 0, neonB = 255;
    // LSC slot names, same order/ids as the game's mod table (0-48).
    const char* const kModNames[49] = {
        "Spoiler", "Front bumper", "Rear bumper", "Side skirts", "Exhaust", "Roll cage", "Grille", "Bonnet",
        "Fenders", "Right fender", "Roof", "Engine", "Brakes", "Transmission", "Horn", "Suspension", "Armor",
        "Slot 17", "Turbo", "Slot 19", "Tyre smoke", "Slot 21", "Xenon lights", "Front wheels", "Rear wheels",
        "Plate holder", "Vanity plate", "Interior trim", "Ornaments", "Dashboard", "Dials", "Door speakers",
        "Seats", "Steering wheel", "Shift knob", "Plaques", "ICE", "Speakers", "Hydraulics", "Engine block",
        "Air filter", "Strut brace", "Arch cover", "Aerial", "Exterior trim", "Tank", "Windows", "Slot 47",
        "Livery",
    };
    const char* const kHeadlights[13] = {
        "White", "Blue", "Electric blue", "Mint green", "Lime green", "Yellow", "Golden shower",
        "Orange", "Red", "Pony pink", "Hot pink", "Purple", "Blacklight",
    };
    const Fld kColourFlds[] = {
        { "Primary", "Primary", 0, 160, 0 }, { "Secondary", "Secondary", 0, 160, 0 }, { "Pearlescent", "Pearl", 0, 160, 0 },
        { "WheelColor", "Wheel", 0, 160, 0 }, { "Interior", "Interior", 0, 160, 0 }, { "Dashboard", "Dashboard", 0, 160, 0 },
        { "Livery", "Livery", -1, 255, -1 }, { "ModKit", "Mod kit", 0, 255, 0 }, { "PlateIndex", "Plate style", 0, 20, 0 },
        { "CustomPrimaryR", "Custom 1 R", 0, 255, 0 }, { "CustomPrimaryG", "Custom 1 G", 0, 255, 0 }, { "CustomPrimaryB", "Custom 1 B", 0, 255, 0 },
        { "CustomSecondaryR", "Custom 2 R", 0, 255, 0 }, { "CustomSecondaryG", "Custom 2 G", 0, 255, 0 }, { "CustomSecondaryB", "Custom 2 B", 0, 255, 0 },
        { "SmokeR", "Smoke R", 0, 255, 0 }, { "SmokeG", "Smoke G", 0, 255, 0 }, { "SmokeB", "Smoke B", 0, 255, 0 },
    };
    const Fld kPerfFlds[] = {
        { "FrontWheels", "Front wheels", -1, 50, -1 }, { "RearWheels", "Rear wheels", -1, 50, -1 }, { "XenonColor", "Xenon colour", -1, 30, -1 },
        { "Engine", "Engine", -1, 10, -1 }, { "Brakes", "Brakes", -1, 10, -1 }, { "Transmission", "Transmission", -1, 10, -1 },
        { "Suspension", "Suspension", -1, 10, -1 }, { "Armor", "Armor", -1, 10, -1 },
    };
    constexpr int kColourCount = (int)(sizeof(kColourFlds) / sizeof(kColourFlds[0])), kPerfCount = (int)(sizeof(kPerfFlds) / sizeof(kPerfFlds[0]));
    int colourVal[kColourCount] = {}, perfVal[kPerfCount] = {};
    const char* const kWheelTypes[] = { "Sport", "Muscle", "Lowrider", "SUV", "Off-road", "Tuner", "Bike", "High-end", "Benny's", "Formula", "Street", "Cult" };
    const char* const kTints[] = { "None", "Black", "Dark smoke", "Light smoke", "Stock", "Clear", "Pure black" };

    // Auto-dump: composed text for the Dump tab (native RVAs are baked from gtadump: GTA V CUSA00411 1.57).
    std::string dumpText = "";   // full dump text, "" = nothing dumped yet
    std::string dumpHead = "";   // vehicle the dump was taken from ("64  Zentorno")
    int dumpVehId = -1;          // core id of the dumped vehicle

    // Players: copy car / force kill
    int playerSel = -1;
    int killerSel = -1;

    // Data browser
    DataSet datasets[4] = { { "Vehicles", "vehicles.txt" }, { "Weapons", "WeaponList.ini" }, { "Peds", "PedList.ini" }, { "Objects", "ObjectList.ini" } };
    int dataSel = 0;
    char dataSearch[64] = "";

    // Look
    int presetIdx = 1;   // Onyx
    int fxMode = 1;
    int fxDensity = 60;
    bool glow = true;
    int roundingPct = 8;

    // Game UI colour: HUD palette entries used by the online pause menu, player list and bars.
    struct HudRow { int index = 0; std::string name; int r = 255, g = 255, b = 255, a = 255; };
    std::vector<HudRow> hudRows;
    // The hex field is the source of truth; hudR/G/B hold the last successfully parsed value.
    char hudHexBuf[10] = "FFFFFF";
    int hudR = 255, hudG = 255, hudB = 255;
    bool hudHexOk = true;
    bool hudAuto = true;             // apply the colour automatically when GTA connects
    bool hudApplyOnConnect = false;  // set by the state event, consumed once the game is usable
    bool hudLoaded = false;
    std::string hudNote = "Connect to the game, then press READ PALETTE.";

    // Overlay tabs and the banner exporter (see banner_export.h: image -> interaction_bgd DDS).
    int hudTab = 0;
    std::string bannerPath;
    bannerpack::Image bannerPixels;
    ID3D11Texture2D* bannerTex = nullptr;
    ID3D11ShaderResourceView* bannerSrv = nullptr;
    int bannerW = 512, bannerH = 128;
    int bannerFit = bannerpack::Cover;    // a banner slot is 4:1, so crop rather than distort
    int bannerFrame = 0;
    int bannerOut = 1;                    // 0 = game texture for OpenIV, 1 = menu header file (512x512 DXT5)
    int bannerLayout = 0;                 // BC1 block order: 0 = the console's own order, 1 = plain rows
    bool bannerMemFound = false;
    std::string bannerMemNote = "Locate the header texture with GTA running, then apply the picture.";
    std::string bannerNote = "Choose a PNG, JPG, GIF or DDS to build the banner texture.";

    int page = 0, activePage = 0;
    float pageAlpha = 1.f;

    // ------------------------------------------------------------------------------------------------
    // Core bridge
    // ------------------------------------------------------------------------------------------------
    void PushLog(const std::string& s)
    {
        char t[16];
        SYSTEMTIME tm; GetLocalTime(&tm);
        snprintf(t, sizeof t, "%02d:%02d:%02d", tm.wHour, tm.wMinute, tm.wSecond);
        logLines.push_back(std::string("[") + t + "] " + s);
        if (logLines.size() > 300) logLines.pop_front();
    }

    void Toast_(const std::string& text, const ImVec4& col)
    {
        toasts.push_back({ text, col, ImGui::GetTime() });
        if (toasts.size() > 5) toasts.erase(toasts.begin());
    }

    int Req(const char* cmd, Json args = Json::Object(), std::function<void(const Json&)> cb = nullptr)
    {
        if (!core.Running()) { Toast_("The core is not running.", theme::bad); return 0; }
        const int id = core.Send(cmd, std::move(args));
        if (cb && id) pending[id] = std::move(cb);
        return id;
    }

    Json Opts()
    {
        Json j = Json::Object();
        j["slot"] = opt.slot;
        j["save"] = opt.save;
        j["verify"] = opt.verify;
        j["turbo"] = opt.turbo;
        return j;
    }

    bool CanRun() { return st.game && !st.busy; }
    bool CanRunChar() { return CanRun() && opt.slot >= 0; }

    void HandleMessage(const Json& m)
    {
        const std::string ev = m.get("ev").str();
        if (ev == "log")
            PushLog(m.get("msg").str());
        else if (ev == "state" && demo) {}
        else if (ev == "state")
        {
            const bool wasGame = st.game;      // auto-apply the UI colour on a fresh connection
            st.ps4 = m.get("ps4").boolean();
            st.game = m.get("game").boolean();
            st.busy = m.get("busy").boolean();
            st.title = m.get("title").str();
            st.fw = m.get("fw").str("N/D");
            st.titleId = m.get("titleId").str("N/D");
            st.patch = m.get("patch").str("N/D");
            st.preflight = m.get("preflight").str();
            st.pid = (int)m.get("pid").num(-1);
            if (!st.busy) { progDone = progTotal = 0; }
            if (!st.game && wasGame)
            {
                playersInFlight = 0;
                ++playersGeneration;   // drop any roster reply that was still on the wire
            }
            if (st.game && !wasGame)
                hudApplyOnConnect = true;
        }
        else if (ev == "progress")
        {
            progDone = (int)m.get("done").num();
            progTotal = (int)m.get("total").num();
        }
        else if (ev == "result")
        {
            const bool ok = m.get("ok").boolean();
            const std::string msg = m.get("msg").str();
            const std::string cmd = m.get("cmd").str();
            // Bulk outfit work answers once per slot; those replies and plain slot reads stay in the
            // panels instead of flooding the toast stack.
            const bool bulk = outExp.active || outImp.active;
            const bool quiet = cmd == "hello" || cmd == "players" || cmd == "veh_list" || cmd == "garage_zones" ||
                cmd == "overlay_colours" ||
                (cmd == "outfit_get" && ok) ||
                (bulk && (cmd == "outfit_list" || cmd == "outfit_get" || cmd == "outfit_set" || cmd == "outfit_set_name"));
            if (!quiet && !msg.empty())
            {
                lastMsg = msg; lastOk = ok;
                Toast_(msg, ok ? theme::good : theme::bad);
                PushLog(msg);
            }
            auto it = pending.find((int)m.get("id").num());
            if (it != pending.end())
            {
                auto cb = it->second;
                pending.erase(it);
                cb(m);
            }
        }
        else if (ev == "dead")
        {
            coreDead = true;
            st.busy = false;
            progDone = progTotal = 0;
            pending.clear();          // a dead core never answers; drop the callbacks
            playersInFlight = 0;
            ++playersGeneration;
            outExp.active = outImp.active = false;
            outExp.ok = outImp.ok = false;
            if (outExp.total > 0) outExp.note = "The core process ended; the export did not finish.";
            if (outImp.total > 0) outImp.note = "The core process ended; the import did not finish.";
            lastMsg = "The core process ended"; lastOk = false;
            PushLog("The core process ended.");
        }
    }

    void PumpCore()
    {
        std::deque<Json> msgs;
        core.Poll(msgs);
        for (const Json& m : msgs) HandleMessage(m);
    }

    // Runs work now, or after the confirmation dialog when "Ask before applying" is on.
    void AskThen(const std::string& title, const std::string& body, std::function<void()> go)
    {
        if (!opt.confirm) { go(); return; }
        confirm.request = true;
        confirm.title = title;
        confirm.body = body;
        confirm.go = std::move(go);
    }

    // ------------------------------------------------------------------------------------------------
    // Settings file
    // ------------------------------------------------------------------------------------------------
    std::string SettingsPath() { return FcHome() + "\\fc.ini"; }

    void SaveSettings()
    {
        char buf[2048];
        const int used = snprintf(buf, sizeof buf,
            "ip=%s\npayload=%d\nftp=%d\npreset=%d\naccent=%.4f,%.4f,%.4f\nfx=%d\ndensity=%d\nanim=%d\nopacity=%.2f\nrounding=%d\nglow=%d\nsave=%d\nverify=%d\nconfirm=%d\nturbo=%d\nlog=%d\nslot=%d\nhudhex=%s\nhudauto=%d\nbanner=%d\nbannerpath=%s\nbannerw=%d\nbannerh=%d\nbannerfit=%d\nbannerframe=%d\nbannerout=%d\nbannerlay=%d\n",
            ipBuf, payloadPort, ftpPort, presetIdx, theme::accent.x, theme::accent.y, theme::accent.z, fxMode, fxDensity,
            ui::animations ? 1 : 0, ui::bg_opacity, roundingPct, glow ? 1 : 0, opt.save, opt.verify, opt.confirm, opt.turbo, opt.showLog, opt.slot,
            hudHexBuf, hudAuto ? 1 : 0, opt.banner ? 1 : 0, bannerPath.c_str(), bannerW, bannerH, bannerFit, bannerFrame, bannerOut, bannerLayout);
        (void)used;
        WriteFile(SettingsPath(), buf);
    }

    void LoadSettings()
    {
        bool accentSet = false;
        for (const std::string& line : SplitLines(ReadFile(SettingsPath())))
        {
            size_t eq = line.find('=');
            if (eq == std::string::npos) continue;
            const std::string k = line.substr(0, eq), v = line.substr(eq + 1);
            if (k == "ip") SetBuf(ipBuf, sizeof ipBuf, v);
            else if (k == "payload") { int p = atoi(v.c_str()); if (p > 0) payloadPort = std::clamp(p, 1, 65535); }
            else if (k == "ftp") { int p = atoi(v.c_str()); if (p > 0) ftpPort = std::clamp(p, 1, 65535); }
            else if (k == "preset") presetIdx = std::clamp(atoi(v.c_str()), 0, theme::kPresetCount - 1);
            else if (k == "accent") { float r, g, b; if (sscanf(v.c_str(), "%f,%f,%f", &r, &g, &b) == 3) { theme::accent = ImVec4(r, g, b, 1.f); accentSet = true; } }
            else if (k == "fx") fxMode = std::clamp(atoi(v.c_str()), 0, 3);
            else if (k == "density") fxDensity = std::clamp(atoi(v.c_str()), 5, 100);
            else if (k == "anim") ui::animations = atoi(v.c_str()) != 0;
            else if (k == "opacity") ui::bg_opacity = std::clamp((float)atof(v.c_str()), 0.4f, 1.f);
            else if (k == "rounding") roundingPct = std::clamp(atoi(v.c_str()), 0, 16);
            else if (k == "glow") glow = atoi(v.c_str()) != 0;
            else if (k == "save") opt.save = atoi(v.c_str()) != 0;
            else if (k == "verify") opt.verify = atoi(v.c_str()) != 0;
            else if (k == "confirm") opt.confirm = atoi(v.c_str()) != 0;
            else if (k == "turbo") opt.turbo = atoi(v.c_str()) != 0;
            else if (k == "log") opt.showLog = atoi(v.c_str()) != 0;
            else if (k == "slot") opt.slot = std::clamp(atoi(v.c_str()), -1, 1);
            else if (k == "hudhex") SetBuf(hudHexBuf, sizeof hudHexBuf, v);
            else if (k == "hudauto") hudAuto = atoi(v.c_str()) != 0;
            else if (k == "banner") opt.banner = atoi(v.c_str()) != 0;
            else if (k == "bannerpath") bannerPath = v;
            else if (k == "bannerw") bannerW = std::clamp(atoi(v.c_str()), 4, 4096);
            else if (k == "bannerh") bannerH = std::clamp(atoi(v.c_str()), 4, 4096);
            else if (k == "bannerfit") bannerFit = std::clamp(atoi(v.c_str()), 0, 2);
            else if (k == "bannerframe") bannerFrame = std::max(0, atoi(v.c_str()));
            else if (k == "bannerout") bannerOut = std::clamp(atoi(v.c_str()), 0, 1);
            else if (k == "bannerlay") bannerLayout = std::clamp(atoi(v.c_str()), 0, bannerpack::BannerLayoutCount() - 1);
        }
        theme::Apply(presetIdx, accentSet);
        ui::rounding = (float)roundingPct;
    }

    // ------------------------------------------------------------------------------------------------
    // Properties: ownership is read from the game's live stats + script globals (prop_own);
    // the id -> interior names below are the build-2372 game names (am_mp_property_ext.c func_6828).
    // ------------------------------------------------------------------------------------------------
    std::string FindFile(const std::string& name)
    {
        const std::string dir = ExeDir();
        const std::string home = FcHome();
        const std::string tries[] = { home + "\\" + name, home + "\\data\\" + name, dir + "\\" + name, dir + "\\data\\" + name, dir + "\\..\\" + name, dir + "\\..\\..\\" + name, dir + "\\..\\core\\" + name };
        for (const std::string& t : tries) if (FileExists(t)) return t;
        return {};
    }

    // Real property names per catalog id (Dynasty 8 / Dynasty 8 Executive / MC / CEO garages).
    // Ids match the game's property catalog used by am_mp_property_ext.c and the online id lists.
    static const char* const kAptNames[85] = {
    "Eclipse Towers, Apt 31", "Eclipse Towers, Apt 9", "Eclipse Towers, Apt 40", "Eclipse Towers, Apt 5", "3 Alta St, Apt 10",
    "3 Alta St, Apt 57", "Del Perro Heights, Apt 20", "1162 Power St, Apt 3", "0605 Spanish Ave, Apt 1", "0604 Las Lagunas Blvd, Apt 4",
    "0184 Milton Rd, Apt 13", "The Royale, Apt 19", "0504 S Mo Milton Dr", "0115 Bay City Ave, Apt 45", "0325 South Rockford Dr",
    "Dream Tower, Apt 15", "2143 Las Lagunas Blvd, Apt 9", "1561 San Vitas St, Apt 2", "0112 S Rockford Dr, Apt 13", "2057 Vespucci Blvd, Apt 1",
    "0069 Cougar Ave, Apt 19", "1237 Prosperity St, Apt 21", "1115 Blvd Del Perro, Apt 18", "0120 Murrieta Heights", "Unit 14 Popular St",
    "Unit 2 Popular St", "331 Supply St", "Unit 1 Olympic Fwy", "0754 Roy Lowenstein Blvd", "12 Little Bighorn Ave",
    "Unit 124 Popular St", "0552 Roy Lowenstein Blvd", "0432 Davis Ave", "Del Perro Heights, Apt 7", "Weazel Plaza, Apt 101",
    "Weazel Plaza, Apt 70", "Weazel Plaza, Apt 26", "4 Integrity Way, Apt 30", "4 Integrity Way, Apt 35", "Richards Majestic, Apt 4",
    "Richards Majestic, Apt 51", "Tinsel Towers, Apt 45", "Tinsel Towers, Apt 29", "142 Paleto Blvd", "1 Strawberry Ave",
    "1932 Grapeseed Ave", "1920 Senora Way", "2000 Great Ocean Highway", "197 Route 68", "870 Route 68 Approach",
    "1200 Route 68", "8754 Route 68", "1905 Davis Ave", "1623 South Shambles St", "4531 Dry Dock St",
    "1337 Exceptionalists Way", "Unit 76 Greenwich Parkway", "Garage Innocence Blvd", "634 Blvd Del Perro", "0897 Mirror Park Blvd",
    "Eclipse Towers, Apt 3", "Del Perro Heights, Apt 4", "Richards Majestic, Apt 2", "Tinsel Towers, Apt 42", "4 Integrity Way, Apt 28",
    "4 Hangman Ave", "12 Sustancia Rd", "4584 Procopio Dr", "4401 Procopio Dr", "0232 Paleto Blvd",
    "140 Zancudo Ave", "1893 Grapeseed Ave", "3655 Wild Oats Drive", "2044 North Conker Avenue", "2868 Hillcrest Avenue",
    "2862 Hillcrest Avenue", "3677 Whispymound Drive", "2117 Milton Road", "2866 Hillcrest Avenue", "2874 Hillcrest Avenue",
    "2113 Mad Wayne Thunder Drive", "2045 North Conker Avenue", "Eclipse Towers, Penthouse 1", "Eclipse Towers, Penthouse 2", "Eclipse Towers, Penthouse 3"
    };

    std::string PropName(const PropRow& r, int id)
    {
        if (r.family == "house" || r.family.compare(0, 5, "multi") == 0)
            return id >= 1 && id <= 85 ? kAptNames[id - 1] : "";
        if (r.family == "office")
        {
            static const char* t[] = { "Lombank West", "Maze Bank West", "Arcadius Business Center", "Maze Bank Tower" };
            return id >= 87 && id <= 90 ? t[id - 87] : "";
        }
        if (r.family == "clubhouse")
        {
            static const char* t[] = { "Rancho", "Del Perro Beach", "Pillbox Hill", "Great Chaparral", "Paleto Bay", "Sandy Shores",
                                       "La Mesa", "Downtown Vinewood", "Hawick", "Grapeseed", "Paleto Bay", "Vespucci Beach" };
            return id >= 91 && id <= 102 ? t[id - 91] : "";
        }
        if (r.family == "offgar1" || r.family == "offgar2" || r.family == "offgar3")
        {
            // Office garages use one id per office, spaced by 3 (103/106/109/112 = garage 1,
            // 104/107/110/113 = garage 2, 105/108/111/114 = garage 3). The office is
            // (id - base) / 3 with base 103/104/105.
            static const char* t[] = { "Lombank West", "Maze Bank West", "Arcadius Business Center", "Maze Bank Tower" };
            const int base = r.family == "offgar1" ? 103 : r.family == "offgar2" ? 104 : 105;
            const int i = (id - base) / 3;
            return (id - base) % 3 == 0 && i >= 0 && i < 4 ? t[i] : "";
        }
        if (r.family == "iewarehouse" && id == 115) return "Vehicle Warehouse";
        if (r.family == "mansion" && id == 129) return "Mansion - Tongva Hills / West Vinewood / East Vinewood";
        return "";
    }

    // The exact stat the game stores the ownership id in (same names the decompiled purchase
    // flow writes: func_113(3230, id) -> STAT_SET_INT(joaat("mp0_prop_office"), id, 1)).
    std::string PropStatName(const std::string& family)
    {
        if (family == "house") return "property_house";
        if (family.compare(0, 5, "multi") == 0) return "multi_property_" + family.substr(5);
        if (family == "office") return "prop_office";
        if (family == "clubhouse") return "prop_clubhouse";
        if (family == "offgar1") return "prop_office_gar1";
        if (family == "offgar2") return "prop_office_gar2";
        if (family == "offgar3") return "prop_office_gar3";
        if (family == "iewarehouse") return "prop_ie_warehouse";
        return "";
    }

    void ParsePropOwners(const Json& r)
    {
        propRows.clear();
        propActive = (int)r.get("active").num(-1);
        if (r.get("rows").type == Json::Arr)
            for (const Json& e : r.get("rows").a)
            {
                PropRow p;
                p.family = e.get("family").str();
                p.label = e.get("label").str();
                p.id = (int)e.get("id").num();
                p.value = (int)e.get("value").num();
                p.id2 = (int)e.get("id2").num();
                p.ok = e.get("ok").boolean();
                p.idValid = e.get("idvalid").type == Json::Bool ? e.get("idvalid").boolean() : true;
                if (e.get("ids").type == Json::Arr)
                    for (const Json& v : e.get("ids").a)
                        p.ids.push_back((int)v.num());
                const std::string range = e.get("range").str();
                const size_t dots = range.find("..");
                p.lo = 1; p.hi = 85;
                if (dots != std::string::npos)
                {
                    p.lo = atoi(range.substr(0, dots).c_str());
                    p.hi = atoi(range.c_str() + dots + 2);
                }
                if (p.hi < p.lo) { p.hi = p.lo = p.id > 0 ? p.id : p.lo; }
                if (e.get("upgrades").type == Json::Arr)
                    for (const Json& u : e.get("upgrades").a)
                        p.upgrades.push_back((int)u.num());
                if (e.get("edit_names").type == Json::Arr)
                    for (const Json& n : e.get("edit_names").a)
                        p.editNames.push_back(n.str());
                propRows.push_back(p);
            }

        propSession.clear();
        const Json& s = r.get("session");
        if (s.type == Json::Obj)
        {
            const int pid = (int)s.get("pid").num();
            const int cur = (int)s.get("current").num();
            const std::string note = s.get("note").str();
            if (!note.empty())
                propSession = note;
            else if (pid < 0)
                propSession = "Local player index not found (session data not available).";
            else
            {
                propSession = "Local player index " + std::to_string(pid)
                    + (cur > 0 ? ", home property id " + std::to_string(cur) : ", no game home property");
                std::string biz;
                if (s.get("owned").type == Json::Arr)
                    for (const Json& o : s.get("owned").a)
                    {
                        const int slot = (int)o.get("slot").num(), id = (int)o.get("id").num();
                        if (id > 0) biz += (biz.empty() ? "" : ", ") + std::to_string(slot) + " = id " + std::to_string(id);
                    }
                if (!biz.empty()) propSession += "; businesses in session: " + biz;
            }
        }
        if (propRowSel >= (int)propRows.size()) propRowSel = 0;
        if (!propRows.empty())
            propId = std::clamp(propId, propRows[std::clamp(propRowSel, 0, (int)propRows.size() - 1)].lo,
                                propRows[std::clamp(propRowSel, 0, (int)propRows.size() - 1)].hi);
    }

    void ReadPropertyOwners()
    {
        propSlotDone = opt.slot;
        Req("prop_own", Opts(), [](const Json& r) { ParsePropOwners(r); });
    }

    // Keeps the core's read-back line ("MP0_prop_office reads 90") and refreshes the rows.
    void NotePropertyWrite(const Json& r)
    {
        const std::string msg = r.get("msg").str();
        propLast = msg.empty() ? "Property write finished." : msg;
        propLastOk = r.get("ok").boolean();
        ReadPropertyOwners();
        // The game mirrors the ownership stats into its script globals about 0.6 s later;
        // re-read once after that so the GAME SESSION line shows whether the game took it.
        propRefreshAt = ImGui::GetTime() + 1.5;
    }

    // The core returns the full text dump plus a one-line summary; keep the text and write
    // it next to fc.ini so the user can open it without a dialog.
    void ParsePropDump(const Json& r)
    {
        propDump = r.get("dump").str();
        propDumpTable = r.get("table").boolean();
        const int count = (int)r.get("count").num();
        propDumpHead = "GTA V " + st.patch + " - " + std::to_string(count) + " property stats, " +
            (propDumpTable ? "live stat table found" : "live stat table not found");
        if (propDump.empty())
        {
            propDumpHead = "The core returned an empty dump.";
            propDumpPath.clear();
            return;
        }
        propDumpPath = FcHome() + "\\prop_indexes.txt";
        if (!WriteFile(propDumpPath, propDump))
            propDumpPath = "(could not write prop_indexes.txt)";
    }

    void DumpPropertyIndexes()
    {
        propDump.clear();
        propDumpPath.clear();
        propDumpHead = "Reading the property stat indexes...";
        Req("prop_dump", Opts(), [](const Json& r) { ParsePropDump(r); });
    }

    void UnlockProperty(bool clear)
    {
        if (propRows.empty()) return;
        const int sel = std::clamp(propRowSel, 0, (int)propRows.size() - 1);
        const PropRow row = propRows[sel];
        propId = std::clamp(propId, row.lo, row.hi);
        const int id = propId;                                                    // captured: rows can refresh
        const std::string family = row.family;                                    // captured with the id it belongs to
        const std::string what = clear ? "Clear " + row.label : "Unlock " + row.label + " (id " + std::to_string(id) + ")";
        const bool edits = !clear && propEdits;
        AskThen(what, (clear
            ? "Writes 0 into the ownership stats of '" + row.label + "' on the chosen character."
            : "Marks the property as owned on the chosen character exactly like an in-game purchase. No money is spent."
              + std::string(edits ? " Full edits also writes the decor/name/upgrade values from the rich account." : ""))
            + " The game re-reads the stat within a second; the tool saves the stats afterwards.", [clear, id, family, edits] {
            Json a = Opts();
            a["family"] = family;
            a["prop_id"] = id;
            a["clear"] = clear;
            if (edits) a["max"] = 1;
            Req("prop_unlock", a, [](const Json& r) { NotePropertyWrite(r); });
        });
    }

    int OwnedApartmentCount()
    {
        int n = 0;
        for (const PropRow& r : propRows)
            if ((r.family == "house" || (r.family.compare(0, 5, "multi") == 0)) && r.id != 0)
                n++;
        return n;
    }

    // One-click full property unlocker: unlocks every family the tool knows on this build
    // (the same catalog ids the rich reference account carries, including the mansion).
    // The apartment cap is bypassed on purpose and no price/value stat is ever written.
    void UnlockAllProperties(bool maxed)
    {
        const std::string what = maxed ? "Unlock ALL properties with full upgrades"
                                       : "Unlock ALL properties";
        AskThen(what, "Marks every property family as owned on the chosen character exactly like an in-game purchase: "
            "apartments + second homes, office, clubhouse, office garages, vehicle warehouse, hangar, facility, "
            "nightclub + garages, arena garages, casino garage, arcade, auto shop and the mansion"
            + std::string(maxed ? ", including the office and mansion upgrade satellites" : "")
            + ". The 5-apartment cap is bypassed so all ten apartment slots unlock. No money is spent. "
            "The game re-reads the stats within a second; the tool saves the stats afterwards.", [maxed] {
            Json a = Opts();
            if (maxed) a["max"] = 1;
            Req("prop_unlock_all", a, [](const Json& r) { NotePropertyWrite(r); });
        });
    }

    // ------------------------------------------------------------------------------------------------
    // Data browser (vehicles.txt + the gta-v-data-dumps lists)
    // ------------------------------------------------------------------------------------------------
    void LoadDataset(DataSet& ds)
    {
        ds.loaded = true;
        ds.rows.clear();
        const std::string path = FindFile(ds.file);
        if (path.empty()) { ds.error = ds.file + " not found (it ships in the data folder next to the exe)."; return; }
        ds.error.clear();
        for (const std::string& raw : SplitLines(ReadFile(path)))
        {
            if (raw.empty() || raw[0] == '#') continue;
            DataRow r;
            if (raw.find('|') != std::string::npos)
            {
                // hash|model|display|class|class_id|type|manufacturer
                std::vector<std::string> p;
                size_t i = 0;
                while (true) { size_t e = raw.find('|', i); p.push_back(raw.substr(i, e == std::string::npos ? std::string::npos : e - i)); if (e == std::string::npos) break; i = e + 1; }
                if (p.size() < 4) continue;
                r.hash = p[0]; r.name = p[1]; r.display = p[2]; r.extra = p[3] + (p.size() > 6 ? "  " + p[6] : "");
            }
            else
            {
                size_t eq = raw.find('=');
                if (eq == std::string::npos) { r.name = Trim(raw); }
                else { r.name = Trim(raw.substr(0, eq)); r.hash = Trim(raw.substr(eq + 1)); }
            }
            if (r.name.empty()) continue;
            r.hay = Lower(r.name + " " + r.display + " " + r.hash);
            ds.rows.push_back(std::move(r));
        }
    }

    // ------------------------------------------------------------------------------------------------
    // Layout
    // ------------------------------------------------------------------------------------------------
    constexpr float M = 8.f, HeaderH = 58.f, Gap = 10.f, FooterH = 34.f;
    ImRect kHeader, kContent, kFooter, kA, kB, kC, kD, kLeft, kRight, kTop, kBottom, kFull;
    ImRect kRTop, kRBot;   // right column split 38 / 62

    void UpdateLayout()
    {
        const float W = app::kWidth, H = app::kHeight, pad = 12.f, gap = 12.f;
        kHeader = ImRect(M, M, W - M, M + HeaderH);
        kContent = ImRect(M, M + HeaderH + Gap, W - M, H - M);
        ui::chrome.tab_strip = ImRect(kContent.Min.x + pad, kContent.Min.y + pad, kContent.Max.x - pad, kContent.Min.y + pad + 42.f);
        kFooter = ImRect(kContent.Min.x + pad, kContent.Max.y - pad - FooterH, kContent.Max.x - pad, kContent.Max.y - pad);
        const float top = ui::chrome.tab_strip.Max.y + gap, bottom = kFooter.Min.y - gap;
        const float x0 = kContent.Min.x + pad, x1 = kContent.Max.x - pad;
        const float colW = (x1 - x0 - gap) * 0.5f, mid = top + (bottom - top - gap) * 0.5f;
        kA = ImRect(x0, top, x0 + colW, mid);
        kB = ImRect(x0, mid + gap, x0 + colW, bottom);
        kC = ImRect(x1 - colW, top, x1, mid);
        kD = ImRect(x1 - colW, mid + gap, x1, bottom);
        kLeft = ImRect(x0, top, x0 + colW, bottom);
        kRight = ImRect(x1 - colW, top, x1, bottom);
        kTop = ImRect(x0, top, x1, mid);
        kBottom = ImRect(x0, mid + gap, x1, bottom);
        kFull = ImRect(x0, top, x1, bottom);
        const float rm = top + (bottom - top - gap) * 0.38f;
        kRTop = ImRect(x1 - colW, top, x1, rm);
        kRBot = ImRect(x1 - colW, rm + gap, x1, bottom);
    }

    // ------------------------------------------------------------------------------------------------
    // Pages
    // ------------------------------------------------------------------------------------------------
    void StatusRow(const char* label, const std::string& value, bool good)
    {
        ui::LabelValue(label, value.c_str(), good ? theme::good : theme::dim);
    }

    void Heading(const char* text)
    {
        PushFont(fonts::bold);
        PushStyleColor(ImGuiCol_Text, theme::text);
        TextUnformatted(text);
        PopStyleColor();
        PopFont();
    }

    // ---- Main -------------------------------------------------------------------------------------
    void KdRow(const char* label, const char* mode, double* dv, int* iv, const char* verb)
    {
        const float y0 = GetCursorPosY();
        SetCursorPosY(y0 + 9.f);
        PushFont(fonts::sm); PushStyleColor(ImGuiCol_Text, theme::dim); TextUnformatted(label); PopStyleColor(); PopFont();
        SameLine(86.f);
        SetCursorPosY(y0);
        if (dv) ui::InputDouble(mode, dv, 120.f); else ui::InputInt(mode, iv, 120.f);
        SameLine(0, 10.f);
        SetCursorPosY(y0 + 3.f);
        if (ui::Button((std::string(verb) + "###kd" + mode).c_str(), 100.f, false, false, CanRun()))
        {
            const std::string m = mode;
            AskThen("K/D", m == "ratio" ? "Writes the K/D ratio on your account."
                : m == "kills" ? "Adds these kills on your account (writes +value)."
                : "Adds these deaths on your account (writes +value).",
                [m, dv, iv] { Json a = Opts(); a["mode"] = m; a["value"] = dv ? *dv : (double)*iv; Req("kd", a); });
        }
        SetCursorPosY(y0 + 44.f);
    }

    void PageMain()
    {
        if (ui::BeginPanel("##conn", kA, "CONNECTION"))
        {
            ui::Input("ip", "PS5 IP address", ipBuf, sizeof ipBuf);
            ui::Gap(2);
            BeginGroup(); ui::Caption("Payload port"); ui::InputInt("payload", &payloadPort, 110.f); EndGroup();
            SameLine(0, 14.f);
            BeginGroup(); ui::Caption("FTP port"); ui::InputInt("ftp", &ftpPort, 110.f); EndGroup();
            ui::Gap(4);
            if (ui::Button(st.ps4 ? "DISCONNECT PS5" : "1.  CONNECT PS5", 0.f, !st.ps4, st.ps4, !st.busy))
            {
                if (st.ps4) Req("disconnect");
                else
                {
                    Json a = Json::Object(); a["ip"] = std::string(ipBuf); a["payload"] = payloadPort;
                    Req("connect_ps4", a);
                    SaveSettings();
                }
            }
            if (ui::Button(st.game ? "GTAV CONNECTED (reconnect)" : "2.  CONNECT GTAV", 0.f, !st.game, false, st.ps4 && !st.busy))
            {
                Json a = Json::Object(); a["ip"] = std::string(ipBuf); a["ftp"] = ftpPort;
                Req("connect_game", a, [](const Json& r) {
                    if (r.get("needAssume").boolean())
                        AskThen("Game version", r.get("msg").str(), [] {
                            Json b = Json::Object(); b["ip"] = std::string(ipBuf); b["ftp"] = ftpPort; b["assume"] = true;
                            Req("connect_game", b);
                        });
                });
            }
        }
        ui::EndPanel();

        if (ui::BeginPanel("##char", kB, "CHARACTER & OPTIONS"))
        {
            ui::Caption("Stats character");
            static const char* chars[] = { "Character 1", "Character 2" };
            int cur = opt.slot;
            if (ui::Segment("char", chars, 2, &cur)) { opt.slot = cur; SaveSettings(); }
            ui::Gap(6);
            bool c = false;
            c |= ui::Toggle("Save after write", &opt.save);
            c |= ui::Toggle("Verify read-back (slow)", &opt.verify);
            c |= ui::Toggle("Ask before applying", &opt.confirm);
            c |= ui::Toggle("Turbo batch writes", &opt.turbo);
            if (c) SaveSettings();
            ui::Gap(4);
            ui::Caption("Fast run, K/D, properties and lists need a character. Change session afterwards to see new values.");
        }
        ui::EndPanel();

        if (ui::BeginPanel("##quick", kC, "QUICK ACTIONS"))
        {
            const bool ch = CanRunChar();
            const float half = (GetContentRegionAvail().x - 8.f - 8.f) * 0.5f;
            if (ui::Button("UNLOCK FAST RUN", half, true, false, ch))
                AskThen("Fast run", "Sets the six ability stats to -1 on the chosen character.", [] { Req("fast_run", Opts()); });
            SameLine(0, 8.f);
            if (ui::Button("TELEPORT TO SHOP", half, false, false, CanRun()))
                AskThen("Teleport", "Moves your character to the clothing shop.", [] { Req("teleport_shop", Opts()); });
            ui::Gap(2);
            KdRow("K/D ratio", "ratio", &kdRatio, nullptr, "Apply");
            KdRow("Kills", "kills", nullptr, &kdKills, "Set");
            KdRow("Deaths", "deaths", nullptr, &kdDeaths, "Set");
        }
        ui::EndPanel();

        if (ui::BeginPanel("##sess", kD, "SESSION"))
        {
            StatusRow("PS5", st.ps4 ? "connected" : "offline", st.ps4);
            StatusRow("Firmware", st.fw, st.ps4);
            StatusRow("Title ID", st.titleId, st.game);
            StatusRow("Patch", st.patch, st.game);
            StatusRow("Preflight", st.preflight, st.game);
            ui::Gap(4);
            Heading("Activity");
            if (opt.showLog)   // the toggle in Options; hide only the log child so the status rows stay visible
            {
                if (BeginChild("##log", ImVec2(GetContentRegionAvail().x - 6.f, GetContentRegionAvail().y), 0, ImGuiWindowFlags_NoBackground))
                {
                    PushFont(fonts::sm);
                    for (const std::string& l : logLines) { PushStyleColor(ImGuiCol_Text, theme::dim); TextWrapped("%s", l.c_str()); PopStyleColor(); }
                    if (GetScrollY() >= GetScrollMaxY() - 4.f) SetScrollHereY(1.f);
                    PopFont();
                }
                EndChild();
            }
            else ui::Caption("Activity log hidden (enable 'Show log' in Options).", theme::dimmer);
        }
        ui::EndPanel();
    }

    // ---- Outfits ----------------------------------------------------------------------------------
    void RefreshOutfits()
    {
        Req("outfit_list", Json::Object(), [](const Json& r) {
            outNames.clear();
            for (const Json& n : r.get("names").a) outNames.push_back(n.str());
            if (outSel >= (int)outNames.size()) outSel = -1;
        });
    }

    void LoadSlot(int slot)
    {
        outSel = slot;
        memset(outParts, 0, sizeof outParts);   // values the reply does not fill stay default, never stale from another slot
        SetBuf(outName, sizeof outName, slot < (int)outNames.size() ? outNames[slot] : "");
        Json a = Json::Object(); a["slot"] = slot;
        Req("outfit_get", a, [](const Json& r) {
            const auto& v = r.get("parts").a;
            for (size_t i = 0; i < v.size() && i < 32; i++) outParts[i] = (int)v[i].num();
        });
    }

    void SaveParts()
    {
        Json a = Json::Object(); a["slot"] = outSel;
        Json arr = Json::Array();
        for (int i = 0; i < 32; i++) arr.push(outParts[i]);
        a["parts"] = arr;
        Req("outfit_set", a);
    }

    void PartRows(int from, int to)
    {
        for (int i = from; i < to; i++)
        {
            const float y0 = GetCursorPosY();
            SetCursorPosY(y0 + 9.f);
            PushFont(fonts::sm); PushStyleColor(ImGuiCol_Text, theme::dim); TextUnformatted(kParts[i].label); PopStyleColor(); PopFont();
            SetCursorPos(ImVec2(130.f, y0));
            ui::InputInt((std::string(kParts[i].key) + "d").c_str(), &outParts[i * 2], 100.f);
            SameLine(0, 12.f);
            ui::InputInt((std::string(kParts[i].key) + "t").c_str(), &outParts[i * 2 + 1], 100.f);
            SetCursorPos(ImVec2(0.f, y0 + 42.f));
        }
    }

    // ---- Outfit backup: every slot as one .json file ------------------------------------------------
    struct OutfitSlot { int slot = 0; std::string name; int parts[32] = {}; unsigned provided = 0; };

    // Same vocabulary the .txt import accepts, in the order the core flattens a slot into 32 values
    // (16 parts x draw/texture).
    const char* const kOutfitJsonKeys[16] = {
        "mask", "hair", "gloves", "legs", "bags", "shoes", "accessories", "undershirt",
        "armor", "decals", "top", "hats", "glasses", "ears", "watches", "bracelets",
    };
    constexpr unsigned kAllParts = 0xFFFFu;

    int OutfitPartIndex(const std::string& key)
    {
        const std::string k = Lower(key);
        for (int i = 0; i < 16; i++) if (k == kOutfitJsonKeys[i]) return i;
        if (k == "bag") return 4;
        if (k == "feet") return 5;
        if (k == "misc") return 6;
        if (k == "torso") return 2;
        if (k == "hat") return 11;
        if (k == "earring" || k == "earrings") return 13;
        if (k == "watch") return 14;
        if (k == "bracelet") return 15;
        return -1;
    }

    std::string JsonString(const std::string& s) { std::string o; Json::Escape(o, s); return o; }

    std::string TimeStamp()
    {
        SYSTEMTIME t; GetLocalTime(&t);
        char b[40];
        snprintf(b, sizeof b, "%04d-%02d-%02d %02d:%02d:%02d", t.wYear, t.wMonth, t.wDay, t.wHour, t.wMinute, t.wSecond);
        return b;
    }

    bool OutfitSlotIsEmpty(const OutfitSlot& s)
    {
        if (!s.name.empty()) return false;
        for (int i = 0; i < 32; i++) if (s.parts[i] != 0) return false;
        return true;
    }

    bool WriteOutfitsJson(const std::string& path, const std::vector<OutfitSlot>& slots, std::string& error)
    {
        std::string o = "{\n";
        o += "  \"format\": \"arise-outfits\",\n";
        o += "  \"version\": 1,\n";
        o += "  \"game\": \"GTA V\",\n";
        o += "  \"character\": " + (opt.slot >= 0 ? std::to_string(opt.slot + 1) : std::string("null")) + ",\n";
        o += "  \"exported\": " + JsonString(TimeStamp()) + ",\n";
        o += "  \"slot_count\": " + std::to_string((int)slots.size()) + ",\n";
        o += "  \"slots\": [\n";
        for (size_t i = 0; i < slots.size(); i++)
        {
            o += "    {\n";
            o += "      \"slot\": " + std::to_string(slots[i].slot + 1) + ",\n";
            o += "      \"name\": " + JsonString(slots[i].name) + ",\n";
            o += "      \"parts\": {\n";
            for (int k = 0; k < 16; k++)
            {
                char pair[32];
                snprintf(pair, sizeof pair, "[%d, %d]", slots[i].parts[k * 2], slots[i].parts[k * 2 + 1]);
                o += "        \"";
                o += kOutfitJsonKeys[k];
                o += "\": ";
                o += pair;
                o += k == 15 ? "\n" : ",\n";
            }
            o += "      }\n";
            o += i + 1 == slots.size() ? "    }\n" : "    },\n";
        }
        o += "  ]\n";
        o += "}\n";
        if (!WriteFile(path, o)) { error = "Could not write " + path; return false; }
        return true;
    }

    // Accepts [draw, texture], {"draw": d, "texture": t} and "draw/texture".
    bool ParseDrawTex(const Json& v, int& draw, int& tex)
    {
        if (v.type == Json::Arr && v.a.size() >= 2) { draw = (int)v.a[0].num(); tex = (int)v.a[1].num(); return true; }
        if (v.type == Json::Obj)
        {
            const Json& d = v.get("draw");
            const Json& t = v.get("texture").type != Json::Null ? v.get("texture") : v.get("tex");
            if (d.type == Json::Num && t.type == Json::Num) { draw = (int)d.num(); tex = (int)t.num(); return true; }
            return false;
        }
        if (v.type == Json::Str)
        {
            const std::string s = Trim(v.str());
            const size_t slash = s.find('/');
            if (slash == std::string::npos) return false;
            draw = atoi(s.substr(0, slash).c_str());
            tex = atoi(s.substr(slash + 1).c_str());
            return true;
        }
        return false;
    }

    // Reads a backup. "slot" is 1-based like the list in the UI; a file without numbers uses the
    // array position. Parts the file does not list are left alone when it is imported.
    bool LoadOutfitsJson(const std::string& path, int slotCount, std::vector<OutfitSlot>& out, std::string& error)
    {
        out.clear();
        const std::string text = ReadFile(path);
        if (text.empty()) { error = "The file is empty or cannot be read."; return false; }
        Json root;
        if (!Json::Parse(text, root)) { error = "That file is not valid JSON."; return false; }
        const Json& list = root.type == Json::Arr ? root : root.get("slots");
        if (list.type != Json::Arr || list.a.empty()) { error = "The file has no 'slots' array."; return false; }

        for (size_t i = 0; i < list.a.size(); i++)
        {
            const Json& entry = list.a[i];
            if (entry.type != Json::Obj) { error = "Slot entry " + std::to_string(i + 1) + " is not an object."; return false; }
            OutfitSlot s;
            s.slot = (int)i;
            const Json& num = entry.get("slot").type != Json::Null ? entry.get("slot") : entry.get("index");
            if (num.type == Json::Num) s.slot = (int)num.num() - 1;
            if (s.slot < 0 || s.slot >= slotCount)
            {
                error = "Slot " + std::to_string(s.slot + 1) + " is out of range: this game has 1-" + std::to_string(slotCount) + ".";
                return false;
            }
            s.name = entry.get("name").str();

            const Json& comps = entry.get("components");
            if (comps.type == Json::Arr && comps.a.size() >= 32)
            {
                for (int k = 0; k < 32; k++) s.parts[k] = (int)comps.a[k].num();
                s.provided = kAllParts;
            }

            const Json& parts = entry.get("parts");
            if (parts.type == Json::Obj)
            {
                for (const auto& kv : parts.o)
                {
                    const int idx = OutfitPartIndex(kv.first);
                    if (idx < 0) continue;   // unknown keys are ignored, not fatal
                    if (!ParseDrawTex(kv.second, s.parts[idx * 2], s.parts[idx * 2 + 1]))
                    {
                        error = "Slot " + std::to_string(s.slot + 1) + ": '" + kv.first +
                                "' must be [draw, texture], {\"draw\": d, \"texture\": t} or \"draw/texture\".";
                        return false;
                    }
                    s.provided |= 1u << idx;
                }
            }
            else if (s.provided == 0)
            {
                error = "Slot " + std::to_string(s.slot + 1) + " has no 'parts' object.";
                return false;
            }
            out.push_back(s);
        }
        return true;
    }

    int OutfitSlotCount() { return outNames.empty() ? 20 : (int)outNames.size(); }

    void StartOutfitExport(const std::string& path)
    {
        if (!core.Running()) { Toast_("The core is not running.", theme::bad); return; }
        outExp = OutfitJob();
        outExp.active = true;
        outExp.note = "Reading the outfit names...";

        auto slots = std::make_shared<std::vector<OutfitSlot>>();
        auto left = std::make_shared<int>(0);
        auto failed = std::make_shared<bool>(false);

        Req("outfit_list", Json::Object(), [slots, left, failed, path](const Json& r) {
            if (!r.get("ok").boolean())
            {
                outExp.active = false; outExp.ok = false;
                outExp.note = r.get("msg").str("Could not read the outfit slots.");
                Toast_(outExp.note, theme::bad);
                return;
            }
            for (const Json& n : r.get("names").a)
            {
                OutfitSlot s;
                s.slot = (int)slots->size();
                s.name = n.str();
                slots->push_back(s);
            }
            if (slots->empty())
            {
                outExp.active = false; outExp.ok = false;
                outExp.note = "The game returned no outfit slots.";
                Toast_(outExp.note, theme::bad);
                return;
            }
            outExp.total = (int)slots->size();
            *left = outExp.total;
            outExp.note = "Reading 0 / " + std::to_string(outExp.total) + " slots...";
            for (size_t i = 0; i < slots->size(); i++)
            {
                Json a = Json::Object(); a["slot"] = (int)i;
                Req("outfit_get", a, [slots, left, failed, path, i](const Json& rr) {
                    if (rr.get("ok").boolean())
                    {
                        const auto& v = rr.get("parts").a;
                        for (size_t k = 0; k < v.size() && k < 32; k++) (*slots)[i].parts[k] = (int)v[k].num();
                    }
                    else *failed = true;
                    outExp.done++;
                    outExp.note = "Reading " + std::to_string(outExp.done) + " / " + std::to_string(outExp.total) + " slots...";
                    if (--*left > 0) return;
                    outExp.active = false;
                    if (*failed)
                    {
                        outExp.ok = false;
                        outExp.note = "Some slots could not be read. Nothing was saved.";
                        Toast_(outExp.note, theme::bad);
                        return;
                    }
                    std::string err;
                    if (!WriteOutfitsJson(path, *slots, err))
                    {
                        outExp.ok = false; outExp.note = err;
                        Toast_(err, theme::bad);
                        return;
                    }
                    outExp.ok = true;
                    outExp.note = "Exported " + std::to_string(slots->size()) + " outfits to " + path;
                    Toast_("Exported " + std::to_string(slots->size()) + " outfits", theme::good);
                    PushLog("Outfits exported: " + path);
                });
            }
        });
    }

    struct OutfitImportJob
    {
        std::vector<OutfitSlot> slots;
        size_t next = 0;
        int written = 0;
        bool failed = false;
        std::string error;
    };

    void WriteNextOutfit(std::shared_ptr<OutfitImportJob> job);
    void SendOutfitParts(const std::shared_ptr<OutfitImportJob>& job, const int* parts, bool nameOk, const std::string& nameMsg);

    void SendOutfitParts(const std::shared_ptr<OutfitImportJob>& job, const int* parts, bool nameOk, const std::string& nameMsg)
    {
        Json a = Json::Object(); a["slot"] = (int)job->slots[job->next].slot;
        Json arr = Json::Array();
        for (int i = 0; i < 32; i++) arr.push(parts[i]);
        a["parts"] = arr;
        Req("outfit_set", a, [job, nameOk, nameMsg](const Json& r) {
            const bool partsOk = r.get("ok").boolean();
            if (!partsOk && job->error.empty()) { job->failed = true; job->error = r.get("msg").str(); }
            if (!nameOk && job->error.empty()) { job->failed = true; job->error = nameMsg; }
            if (nameOk && partsOk) job->written++;
            job->next++;
            outImp.done = (int)job->next;
            WriteNextOutfit(job);
        });
    }

    void WriteNextOutfit(std::shared_ptr<OutfitImportJob> job)
    {
        if (!job) return;
        if (job->next >= job->slots.size())
        {
            outImp.active = false;
            outImp.ok = !job->failed;
            outImp.note = "Imported " + std::to_string(job->written) + " of " + std::to_string(job->slots.size()) + " outfits.";
            if (job->failed) outImp.note += " " + job->error;
            Toast_(outImp.note, job->failed ? theme::warn : theme::good);
            PushLog("Outfits import: " + outImp.note);
            RefreshOutfits();
            if (outSel >= 0) LoadSlot(outSel);
            return;
        }

        const OutfitSlot slot = job->slots[job->next];
        outImp.note = "Writing slot " + std::to_string(slot.slot + 1) + " (" + std::to_string(job->next + 1) +
                      " / " + std::to_string(job->slots.size()) + ")...";

        Json n = Json::Object(); n["slot"] = slot.slot; n["name"] = slot.name;
        Req("outfit_set_name", n, [job, slot](const Json& rn) {
            const bool nameOk = rn.get("ok").boolean();
            const std::string nameMsg = rn.get("msg").str();
            if (slot.provided == kAllParts)
            {
                SendOutfitParts(job, slot.parts, nameOk, nameMsg);
                return;
            }
            // Read the slot first so parts the file does not list keep their value (same as the .txt import).
            Json ga = Json::Object(); ga["slot"] = slot.slot;
            Req("outfit_get", ga, [job, slot, nameOk, nameMsg](const Json& rr) {
                int merged[32] = {};
                const auto& v = rr.get("parts").a;
                for (size_t k = 0; k < v.size() && k < 32; k++) merged[k] = (int)v[k].num();
                for (int i = 0; i < 16; i++)
                    if (slot.provided & (1u << i))
                    {
                        merged[i * 2] = slot.parts[i * 2];
                        merged[i * 2 + 1] = slot.parts[i * 2 + 1];
                    }
                SendOutfitParts(job, merged, nameOk, nameMsg);
            });
        });
    }

    void StartOutfitImport(const std::string& path, const std::vector<OutfitSlot>& slots)
    {
        if (!core.Running()) { Toast_("The core is not running.", theme::bad); return; }
        if (slots.empty())
        {
            outImp.active = false; outImp.ok = false;
            outImp.note = "Nothing to import: every slot in the file is empty.";
            Toast_(outImp.note, theme::bad);
            return;
        }
        auto job = std::make_shared<OutfitImportJob>();
        job->slots = slots;
        outImp = OutfitJob();
        outImp.active = true;
        outImp.total = (int)job->slots.size();
        outImp.note = "Writing slot " + std::to_string(job->slots[0].slot + 1) + " (1 / " + std::to_string(outImp.total) + ")...";
        PushLog("Outfits import started: " + path);
        WriteNextOutfit(job);
    }

    void PageOutfits()
    {
        static int sec = 0;
        static const char* secs[] = { "Slots & name", "Components", "Import", "Export" };
        ui::Pills(secs, 4, &sec);

        if (sec == 0)
        {
            if (ui::BeginPanel("##slots", kLeft, "OUTFIT SLOTS"))
            {
                if (ui::Button("Refresh", 120.f, false, false, st.game)) RefreshOutfits();
                ui::Gap(2);
                if (outNames.empty()) ui::Caption("Connect to the game, go online, then press Refresh.");
                for (size_t i = 0; i < outNames.size(); i++)
                {
                    char lab[96]; snprintf(lab, sizeof lab, "%02d   %s###slot%d", (int)i + 1, outNames[i].empty() ? "(empty)" : outNames[i].c_str(), (int)i);
                    if (ui::Selectable(lab, outSel == (int)i)) LoadSlot((int)i);
                }
            }
            ui::EndPanel();

            if (ui::BeginPanel("##oname", kC, "RENAME"))
            {
                if (outSel < 0) ui::Caption("Pick a slot on the left.");
                else
                {
                    char hdr[48]; snprintf(hdr, sizeof hdr, "Slot %d", outSel + 1);
                    Heading(hdr);
                    ui::Input("name", "Outfit name (31 bytes max)", outName, sizeof outName);
                    char info[48]; snprintf(info, sizeof info, "%d / 31 bytes", (int)strlen(outName));
                    ui::Caption(info, strlen(outName) > 31 ? theme::bad : theme::dim);
                    ui::Gap(4);
                    if (ui::Button("SAVE NAME", 0.f, true, false, st.game && !st.busy && strlen(outName) <= 31))
                    {
                        Json a = Json::Object(); a["slot"] = outSel; a["name"] = std::string(outName);
                        Req("outfit_set_name", a, [](const Json& r) { if (r.get("ok").boolean()) RefreshOutfits(); });
                    }
                    if (ui::Button("Create your name (web)", 0.f)) OpenUrl("https://amethxst.dev/gta-name");
                }
            }
            ui::EndPanel();

            if (ui::BeginPanel("##oact", kD, "ACTIONS"))
            {
                if (ui::Button("Teleport to clothing shop", 0.f, false, false, CanRun()))
                    AskThen("Teleport", "Moves your character to the clothing shop.", [] { Req("teleport_shop", Opts()); });
                ui::Caption("The editor works on the character currently loaded in the game. Press Refresh after going online or changing character.");
            }
            ui::EndPanel();
        }
        else if (sec == 1)
        {
            if (ui::BeginPanel("##clothes", kLeft, "CLOTHING  (drawable / texture)"))
            {
                if (outSel < 0) ui::Caption("Pick a slot in 'Slots & name' first.");
                else PartRows(0, 11);
            }
            ui::EndPanel();
            if (ui::BeginPanel("##props", kC, "PROPS  (drawable / texture)"))
            {
                if (outSel >= 0) PartRows(11, 16);
            }
            ui::EndPanel();
            if (ui::BeginPanel("##pact", kD, "APPLY"))
            {
                if (ui::Button("SAVE COMPONENTS", 0.f, true, false, outSel >= 0 && CanRun())) SaveParts();
                if (ui::Button("Reload from game", 0.f, false, false, outSel >= 0 && st.game)) LoadSlot(outSel);
                ui::Caption("Values are written straight to the slot. Use -1 on a prop to remove it.");
            }
            ui::EndPanel();
        }
        else if (sec == 2)
        {
            if (ui::BeginPanel("##imp", kLeft, "PASTE AN OUTFIT"))
            {
                ui::InputMulti("imptext", importBuf, sizeof importBuf, ImVec2(GetContentRegionAvail().x - 8.f, GetContentRegionAvail().y - 4.f));
            }
            ui::EndPanel();
            if (ui::BeginPanel("##impact", kC, "IMPORT"))
            {
                char hdr[64];
                if (outSel >= 0) snprintf(hdr, sizeof hdr, "Target: slot %d", outSel + 1);
                else snprintf(hdr, sizeof hdr, "Target: none");
                Heading(hdr);
                const int slot = outSel;
                if (ui::Button("IMPORT INTO SLOT", 0.f, true, false, slot >= 0 && CanRun()))
                    AskThen("Import outfit", "Overwrite the slot with the pasted outfit?", [slot] {
                        Json a = Json::Object(); a["slot"] = slot; a["text"] = std::string(importBuf);
                        Req("outfit_import", a, [slot](const Json& r) { if (r.get("ok").boolean()) { RefreshOutfits(); LoadSlot(slot); } });
                    });
                ui::Input("path", "Or load a .txt file", importPath, sizeof importPath);
                if (ui::Button("Browse...", 120.f))
                {
                    std::string f = BrowseFile("Outfit text", "Text (*.txt)\0*.txt\0All files\0*.*\0");
                    if (!f.empty()) { SetBuf(importPath, sizeof importPath, f); SetBuf(importBuf, sizeof importBuf, ReadFile(f)); }
                }
                if (slot < 0) ui::Caption("Pick a slot in 'Slots & name' first.", theme::dim);
            }
            ui::EndPanel();
            if (ui::BeginPanel("##impfmt", kD, "FORMAT"))
            {
                std::string ex = ReadFile(FindFile("outfit_example.txt"));
                PushFont(fonts::sm); PushStyleColor(ImGuiCol_Text, theme::dim);
                TextUnformatted(ex.empty() ? "name = My outfit\ntop = 12/0\nlegs = 5/1\n..." : ex.c_str());
                PopStyleColor(); PopFont();
                ui::Gap(4);
                ui::Caption("To back up or restore every slot at once, use the 'Export' tab.", theme::dimmer);
            }
            ui::EndPanel();
        }
        else
        {
            const bool idle = !outExp.active && !outImp.active;

            if (ui::BeginPanel("##jexp", kLeft, "EXPORT ALL OUTFITS"))
            {
                Heading("Every slot in one .json file");
                ui::Caption("Reads all 20 outfit slots of the character loaded in the game and saves their names and "
                            "components as a single .json backup. Import it later, or on another character, to restore them.");
                ui::Gap(4);
                ui::LabelValue("Character", opt.slot == 0 ? "Character 1" : opt.slot == 1 ? "Character 2" : "not chosen",
                               opt.slot >= 0 ? theme::text : theme::dim);
                const std::string slotsTxt = outNames.empty() ? "not read yet" : std::to_string(outNames.size());
                ui::LabelValue("Slots", slotsTxt.c_str(), outNames.empty() ? theme::dim : theme::text);
                ui::Gap(6);
                if (ui::Button("EXPORT ALL OUTFITS (.json)", 0.f, true, false, CanRun() && idle))
                {
                    char def[80];
                    if (opt.slot >= 0) snprintf(def, sizeof def, "outfits_character%d.json", opt.slot + 1);
                    else snprintf(def, sizeof def, "outfits.json");
                    const std::string f = BrowseSave("Export all outfits", "JSON (*.json)\0*.json\0All files\0*.*\0", def, "json");
                    if (!f.empty()) StartOutfitExport(f);
                }
                if (outExp.active)
                {
                    ui::Gap(4);
                    ui::ProgressBar(outExp.total > 0 ? (float)outExp.done / (float)outExp.total : 0.f,
                                    GetContentRegionAvail().x - 8.f, 6.f, outExp.total == 0);
                }
                if (!outExp.note.empty())
                    ui::Caption(outExp.note.c_str(), outExp.active ? theme::accent : outExp.ok ? theme::good : theme::bad);
            }
            ui::EndPanel();

            if (ui::BeginPanel("##jimp", kRight, "IMPORT OUTFITS (.json)"))
            {
                ui::Caption("Writes the slots of a .json backup into the game. The names and components already "
                            "stored in those slots are replaced.");
                ui::Gap(4);
                const std::string slotCountTxt = std::to_string(OutfitSlotCount());
                ui::LabelValue("Slots in this game", slotCountTxt.c_str(), theme::text);
                ui::Gap(4);
                ui::Input("jpath", "Backup file (.json)", outfitJsonPath, sizeof outfitJsonPath);
                if (ui::Button("Browse...", 120.f))
                {
                    const std::string f = BrowseFile("Import outfits", "JSON (*.json)\0*.json\0All files\0*.*\0");
                    if (!f.empty()) SetBuf(outfitJsonPath, sizeof outfitJsonPath, f);
                }
                ui::Gap(2);
                ui::Toggle("Skip empty slots", &outfitSkipEmpty);
                ui::Gap(4);

                const std::string path = outfitJsonPath;
                if (ui::Button("IMPORT OUTFITS", 0.f, true, false, CanRun() && idle && !path.empty()))
                {
                    std::vector<OutfitSlot> all;
                    std::string err;
                    if (!LoadOutfitsJson(path, OutfitSlotCount(), all, err))
                    {
                        outImp.active = false; outImp.ok = false; outImp.note = err;
                        Toast_(err, theme::bad);
                    }
                    else
                    {
                        std::vector<OutfitSlot> write;
                        for (const OutfitSlot& s : all)
                            if (!(outfitSkipEmpty && OutfitSlotIsEmpty(s))) write.push_back(s);
                        const int skipped = (int)all.size() - (int)write.size();
                        outImp.ok = true;
                        outImp.note = "Loaded " + std::to_string(all.size()) + " slots from the file" +
                                       (skipped ? " (" + std::to_string(skipped) + " empty, skipped)" : "");
                        std::string body = "Writes " + std::to_string(write.size()) + " outfit slot" +
                                           (write.size() == 1 ? "" : "s") + " into the game and replaces what those slots hold.";
                        if (skipped) body += " " + std::to_string(skipped) + " empty slot" + (skipped == 1 ? " is" : "s are") + " skipped.";
                        AskThen("Import outfits", body, [path, write] { StartOutfitImport(path, write); });
                    }
                }
                if (!path.empty() && !FileExists(path)) ui::Caption("That file does not exist.", theme::bad);
                if (outImp.active)
                {
                    ui::Gap(4);
                    ui::ProgressBar(outImp.total > 0 ? (float)outImp.done / (float)outImp.total : 0.f,
                                    GetContentRegionAvail().x - 8.f, 6.f, outImp.total == 0);
                }
                if (!outImp.note.empty())
                    ui::Caption(outImp.note.c_str(), outImp.active ? theme::accent : outImp.ok ? theme::good : theme::bad);
                ui::Gap(4);
                ui::Caption("Export first, then import to restore: the exported file lists all 16 parts of every slot, "
                            "so an import puts the slot back exactly as it was.", theme::dimmer);
            }
            ui::EndPanel();
        }
    }

    // ---- Properties -------------------------------------------------------------------------------
    void OwnershipSection()
    {
        const bool haveRows = !propRows.empty();

        if (ui::BeginPanel("##pown", kLeft, "OWNERSHIP (live from the game)"))
        {
            if (!st.game) ui::Caption("Connect to the game to read property ownership.", theme::warn);
            else if (!CanRunChar()) ui::Caption("Choose Character 1 or Character 2 on Main first.", theme::warn);
            if (ui::Button("Refresh ownership", 0.f, false, false, CanRunChar())) ReadPropertyOwners();
            ui::Gap(2);
            for (size_t i = 0; i < propRows.size(); i++)
            {
                const PropRow& r = propRows[i];
                char idlab[80], right[64];
                snprintf(idlab, sizeof idlab, "%s###pf%zu", r.label.c_str(), i);
                snprintf(right, sizeof right, "%d", r.id);
                if (ui::Selectable(idlab, propRowSel == (int)i, right, nullptr))
                {
                    propRowSel = (int)i;
                    propId = std::clamp(propId, r.lo, r.hi);
                }
            }
            if (propRows.empty() && st.game) ui::Caption("No families read yet.");
            ui::Gap(2);
            char cap[96];
            snprintf(cap, sizeof cap, "Owned apartments: %d / 5 (all apartment slots together).", OwnedApartmentCount());
            ui::Caption(cap, theme::text);
            if (propActive >= 0)
            {
                char act[110];
                snprintf(act, sizeof act, "The game is on Character %d: unlocks are written to that character.", propActive + 1);
                ui::Caption(act, theme::dim);
            }
        }
        ui::EndPanel();

        // Re-read the selection AFTER the list ran: a click this frame changes propRowSel, and the
        // panel below must clamp/display against the row that is actually selected now.
        const int sel = std::clamp(propRowSel, 0, haveRows ? (int)propRows.size() - 1 : 0);
        PropRow row;
        if (haveRows) row = propRows[sel];

        if (ui::BeginPanel("##pact", kRTop, "SELECTED PROPERTY"))
        {
            if (!haveRows)
                ui::Caption("Read the ownership first.", theme::warn);
            else
            {
                ui::Caption(row.label.c_str(), theme::text);
                ui::InputInt("propid", &propId, 90.f);
                propId = std::clamp(propId, row.lo, row.hi);
                // Families whose ids are not contiguous (office garages): snap to the closest
                // real id so the slider can never send an id the core would reject.
                if (!row.ids.empty())
                {
                    int best = row.ids[0], bestDist = std::abs(row.ids[0] - propId);
                    for (int v : row.ids)
                    {
                        const int d = std::abs(v - propId);
                        if (d < bestDist) { best = v; bestDist = d; }
                    }
                    propId = best;
                }
                ui::SliderInt("propslide", &propId, row.lo, row.hi);
                if (!row.ids.empty())
                {
                    int best = row.ids[0], bestDist = std::abs(row.ids[0] - propId);
                    for (int v : row.ids)
                    {
                        const int d = std::abs(v - propId);
                        if (d < bestDist) { best = v; bestDist = d; }
                    }
                    propId = best;
                }
                const std::string name = PropName(row, propId);
                ui::Caption(("Id " + std::to_string(propId) + (name.empty() ? "" : "   (" + name + ")")).c_str(), name.empty() ? theme::dim : theme::text);
                const std::string stat = PropStatName(row.family);
                if (!stat.empty())
                {
                    const int slot = propActive >= 0 ? propActive : (opt.slot >= 0 ? opt.slot : 0);
                    ui::Caption(("Stat: MP" + std::to_string(slot) + "_" + stat + "  (writes " + std::to_string(row.lo) + ".." + std::to_string(row.hi) + ")").c_str(), theme::dim);
                }
                else if (row.family == "mansion")
                {
                    const int slot = propActive >= 0 ? propActive : (opt.slot >= 0 ? opt.slot : 0);
                    ui::Caption(("Stat: MP" + std::to_string(slot) + " index 10876, live hash via game handler - owned value 1, mirror id 129").c_str(), theme::dim);
                }
                ui::Caption(row.ok ? "Ownership stat is readable." : "Could not read the ownership stat.", row.ok ? theme::good : theme::bad);
                if (row.id != 0)
                    ui::Caption(("Currently owned id " + std::to_string(row.id) + (row.idValid ? "" : " (INVALID - not owned in game)") + (row.value != 0 ? ", deed value " + std::to_string(row.value) : "")
                        + (row.id2 != 0 ? ", second deed id " + std::to_string(row.id2) : "")).c_str(), row.idValid ? theme::text : theme::bad);
                if (!row.upgrades.empty())
                {
                    std::string ups;
                    for (size_t u = 0; u < row.upgrades.size(); u++)
                    {
                        std::string n = u < row.editNames.size() ? row.editNames[u] : ("edit " + std::to_string(u));
                        ups += (ups.empty() ? "" : ", ") + n + "=" + std::to_string(row.upgrades[u]);
                    }
                    ui::Caption(("Edits: " + ups).c_str(), theme::dim);
                }

                ui::Gap(4);
                ui::Toggle("Full edits (decor / name / upgrades from the rich account)", &propEdits);
                if (ui::Button("UNLOCK PROPERTY", 0.f, true, false, CanRunChar()))
                    UnlockProperty(false);
                SetCursorPosY(GetCursorPosY() + 2.f);
                if (ui::Button("CLEAR OWNERSHIP", 0.f, true, false, CanRunChar() && row.id != 0))
                    UnlockProperty(true);
                if (!propLast.empty())
                {
                    ui::Gap(2);
                    ui::Caption(propLast.c_str(), propLastOk ? theme::good : theme::bad);
                }
                ui::Caption("No money is spent; the Unlocker toolbar options (save, verify, turbo) apply.", theme::dim);
            }
        }
        ui::EndPanel();

        if (ui::BeginPanel("##psess", kRBot, "GAME SESSION"))
        {
            ui::Caption(propSession.empty() ? "Session data not read yet." : propSession.c_str(), theme::text);
            ui::Gap(2);
            ui::Caption("Max 5 apartments on this build. Offices, clubhouses, office garages, the vehicle warehouse and the mansion have one slot each. Bunker, Agency, Auto shop and Kosatka ownership is server-side.", theme::dimmer);
        }
        ui::EndPanel();
    }

    // One-click unlocker tab: a single button unlocks every property family at once.
    void PropUnlockAllSection()
    {
        if (ui::BeginPanel("##pall", kLeft, "UNLOCK ALL PROPERTIES"))
        {
            if (!st.game) ui::Caption("Connect to the game to unlock properties.", theme::warn);
            else if (!CanRunChar()) ui::Caption("Choose Character 1 or Character 2 on Main first.", theme::warn);
            ui::Caption("Unlocks every property family the tool knows on this build in one run - the same catalog ids the rich reference account carries, including the mansion. The apartment cap is bypassed, so all ten apartment slots unlock.", theme::text);
            ui::Gap(4);
            if (ui::Button("Refresh ownership", 0.f, false, false, CanRunChar())) ReadPropertyOwners();
            int owned = 0;
            for (const PropRow& r : propRows) if (r.id != 0) owned++;
            ui::Caption(("Owned families right now: " + std::to_string(owned) + " of " + std::to_string((int)propRows.size()) + ".").c_str(), theme::dim);
            ui::Gap(2);
            ui::Caption("Not included: bunker and Agency (fixer HQ) - this build has no verified catalog id for them, so writing a guessed id could corrupt the character.", theme::dimmer);
        }
        ui::EndPanel();

        if (ui::BeginPanel("##pallact", kRTop, "ONE-CLICK UNLOCK"))
        {
            ui::Caption("Apartments + second homes, office, clubhouse, office garages, vehicle warehouse, hangar, facility, nightclub + garages, arena garages, casino garage, arcade, auto shop, mansion.", theme::text);
            ui::Caption(("Character: MP" + std::to_string(propActive >= 0 ? propActive : (opt.slot >= 0 ? opt.slot : 0)) +
                " - the character the game is playing.").c_str(), theme::dim);
            ui::Toggle("Full edits (decor, org name, personnel, gun locker, safe, accommodation, upgrades)", &propUnlockAllMax);
            ui::Gap(4);
            if (ui::Button("UNLOCK ALL PROPERTIES", 0.f, true, false, CanRunChar()))
                UnlockAllProperties(propUnlockAllMax);
            if (!propLast.empty())
            {
                ui::Gap(2);
                ui::Caption(propLast.c_str(), propLastOk ? theme::good : theme::bad);
            }
            ui::Caption("No money is spent; the Unlocker toolbar options (save, verify, turbo) apply.", theme::dim);
        }
        ui::EndPanel();

        if (ui::BeginPanel("##pallnote", kRBot, "ABOUT"))
        {
            ui::Caption("Each family's ownership stat receives the verified catalog id from the rich account dump (or the owned flag 1 for the mansion), exactly like the in-game purchase. Full edits also writes the rich account's decor, organization name, personnel, gun locker, safe/cash locker, accommodation and workshop/upgrade values. The deed value stat is left at 0, so no money is spent.", theme::text);
            ui::Gap(2);
            ui::Caption("The run reads every ownership stat back and lists any family that did not land. The mansion stat has no MPx_ name on this build, so its hash is resolved live through the game's index handler. After the write, change session so the game reloads the ownership into its script globals.", theme::dimmer);
        }
        ui::EndPanel();
    }

    void DumpSection()
    {
        if (ui::BeginPanel("##pdump", kLeft, "PROPERTY STAT INDEX DUMP"))
        {
            if (!st.game) ui::Caption("Connect to the game to read the stat table.", theme::warn);
            ui::Caption("Reads every property ownership, deed, decor and upgrade stat, locates the game's live stat table, and writes the exact index + hash + current MP0/MP1 value for this build.", theme::dim);
            ui::Gap(4);
            if (ui::Button("DUMP PROPERTY INDEXES", 0.f, true, false, CanRun()))
                DumpPropertyIndexes();
            if (!propDumpHead.empty())
            {
                ui::Gap(2);
                ui::Caption(propDumpHead.c_str(), propDumpTable ? theme::good : theme::warn);
            }
            if (!propDump.empty())
            {
                ui::Gap(2);
                if (ui::Button("Copy dump", 130.f, false, false, !propDump.empty()))
                { SetClipboardText(propDump.c_str()); Toast_("Dump copied", theme::good); }
                SameLine(0, 8.f);
                if (ui::Button("Save as...", 130.f, false, false, !propDump.empty()))
                {
                    std::string f = BrowseSave("Save property index dump", "Text (*.txt)\0*.txt\0All files\0*.*\0", "prop_indexes.txt", "txt");
                    if (!f.empty())
                    {
                        if (WriteFile(f, propDump)) Toast_("Dump saved", theme::good);
                        else Toast_("Could not write the file", theme::bad);
                    }
                }
                if (!propDumpPath.empty())
                    ui::Caption(("Saved automatically to " + propDumpPath).c_str(), theme::dimmer);
            }
            else
                ui::Caption("No dump yet - press the button above while the game is connected.", theme::dimmer);
        }
        ui::EndPanel();

        if (ui::BeginPanel("##pdumptxt", kRight, "DUMP"))
        {
            if (BeginChild("##propdumptext", ImVec2(0, 0), 0, ImGuiWindowFlags_NoBackground))
            {
                PushFont(fonts::sm);
                PushStyleColor(ImGuiCol_Text, theme::text);
                TextUnformatted(propDump.empty() ? "Press DUMP PROPERTY INDEXES to read the live stat table." : propDump.c_str());
                PopStyleColor();
                PopFont();
            }
            EndChild();
        }
        ui::EndPanel();
    }

    void PageProperties()
    {
        // The ownership rows come from the live game stats; refresh once per page visit and
        // whenever the chosen character changes.
        if (CanRunChar() && propSlotDone != opt.slot) ReadPropertyOwners();
        if (propRefreshAt > 0 && ImGui::GetTime() >= propRefreshAt)
        {
            propRefreshAt = 0;
            if (CanRunChar()) ReadPropertyOwners();
        }

        static const char* secs[] = { "Ownership", "Unlock all", "Stat index dump" };
        ui::Pills(secs, 3, &propSec);
        if (propSec == 0) OwnershipSection();
        else if (propSec == 1) PropUnlockAllSection();
        else DumpSection();
    }

    // ---- Stats ------------------------------------------------------------------------------------
    void ScopeKindControls()
    {
        static const char* scopes[] = { "Character (MPx_)", "Account (MPPLY_)", "Exact name" };
        static const char* kinds[] = { "int", "bool", "float" };
        ui::Input("sname", "Stat name (without prefix for character / account)", statName, sizeof statName);
        ui::Caption("Scope");
        ui::Segment("scope", scopes, 3, &statScope);
        ui::Caption("Type");
        ui::Segment("kind", kinds, 3, &statKind);
        char will[160];
        const char* prefix = statScope == 0 ? (opt.slot == 1 ? "MP1_" : "MP0_") : statScope == 1 ? "MPPLY_" : "";
        snprintf(will, sizeof will, "Will use: %s%s", prefix, statName);
        ui::Caption(will, theme::text);
    }

    Json StatArgs()
    {
        static const char* scopes[] = { "char", "account", "exact" };
        static const char* kinds[] = { "int", "bool", "float" };
        Json a = Opts();
        a["name"] = std::string(statName);
        a["scope"] = scopes[statScope];
        a["kind"] = kinds[statKind];
        a["value"] = std::string(statValue);
        return a;
    }

    void UnlockAllSection()
    {
        if (ui::BeginPanel("##unl", kLeft, "UNLOCK ALL"))
        {
            char line[96];
            snprintf(line, sizeof line, "%d integer, %d bool, %d packed flags, %d packed ints are built in.", unl.i, unl.b, unl.pb, unl.pi);
            ui::Caption(line, theme::text);
            ui::Gap(4);
            ui::Toggle("Integer stats", &unl.wInt);
            ui::Toggle("Bool stats (awards, unlock flags)", &unl.wBool);
            ui::Toggle("Packed flags", &unl.wPBool);
            ui::Toggle("Packed integers", &unl.wPInt);
            ui::Gap(6);
            if (ui::Button("UNLOCK ALL", 0.f, true, false, CanRunChar()))
                AskThen("Unlocker", "Writes every selected value of the built-in unlocker on the chosen character. A wrong value can damage your character or account. Change session afterwards.", [] {
                    Json a = Opts(); a["int"] = unl.wInt; a["bool"] = unl.wBool; a["pbool"] = unl.wPBool; a["pint"] = unl.wPInt;
                    Req("unlocker_run", a);
                });
            if (unl.total == 0) ui::Caption("Unlocker data not loaded yet (core starting).", theme::warn);
        }
        ui::EndPanel();
        if (ui::BeginPanel("##unlnote", kRight, "ABOUT"))
        {
            ui::Caption("The values are stored inside the exe (Unlocker/unlocker.lua at build time); no file has to be picked. The toolbar options on Main (save, verify, turbo) apply.");
            ui::Gap(6);
            for (const std::string& n : unl.notes) { ui::Caption(n.c_str(), theme::dim); ui::Gap(4); }
        }
        ui::EndPanel();
    }

    void PageStats()
    {
        static int top = 0;
        static const char* secs[] = { "Unlock all", "Write", "Read", "Packed", "List" };
        ui::Pills(secs, 5, &top);
        if (top == 0) { UnlockAllSection(); return; }
        const int sec = top - 1;

        if (sec == 0 || sec == 1)
        {
            if (ui::BeginPanel("##stat", kLeft, sec == 0 ? "SET A STAT" : "READ A STAT"))
            {
                ScopeKindControls();
                if (sec == 0)
                {
                    ui::Input("sval", "Value", statValue, sizeof statValue);
                    ui::Gap(4);
                    if (ui::Button("WRITE STAT", 0.f, true, false, CanRun() && (statScope != 0 || opt.slot >= 0)))
                        AskThen("Write stat", std::string("Writes ") + statName + " = " + statValue + ".", [] { Req("stat_set", StatArgs()); });
                }
                else
                {
                    ui::Gap(4);
                    if (ui::Button("READ STAT", 0.f, true, false, st.game && !st.busy && (statScope != 0 || opt.slot >= 0)))
                        Req("stat_get", StatArgs(), [](const Json& r) { readStat = r.get("msg").str(); });
                    if (!readStat.empty()) { ui::Gap(6); Heading(readStat.c_str()); }
                }
            }
            ui::EndPanel();
            if (ui::BeginPanel("##statnote", kRight, "NOTES"))
            {
                ui::Caption("Values are written straight to the game, with no check. A wrong value can damage your character or your account.");
                ui::Gap(6);
                ui::Caption("int is a whole number, bool is true / false, float is a decimal number. Pick the type that matches the stat.");
                ui::Gap(6);
                ui::Caption("Example: CHAR_ABILITY_1_UNLCK, int, -1 on Character 1 unlocks the first ability.");
            }
            ui::EndPanel();
        }
        else if (sec == 2)
        {
            static const char* kinds[] = { "bool flag", "integer" };
            if (ui::BeginPanel("##packed", kLeft, "PACKED VALUE"))
            {
                ui::Input("pidx", "Index", packedIndex, sizeof packedIndex);
                ui::Input("pval", "Value (true/false or number)", packedValue, sizeof packedValue);
                ui::Caption("Type");
                ui::Segment("pkind", kinds, 2, &packedKind);
                ui::Gap(4);
                if (ui::Button("WRITE PACKED", 0.f, true, false, CanRunChar()))
                    AskThen("Packed write", "Writes one packed value on the chosen character.", [] {
                        std::string line = std::string(packedKind == 0 ? "pbool " : "pint ") + packedIndex + " " + packedValue;
                        Json a = Opts(); a["text"] = line; a["title"] = "Packed value"; Req("run_list", a);
                    });
                if (ui::Button("READ BOOL FLAG", 0.f, false, false, CanRunChar() && packedKind == 0))
                {
                    Json a = Opts(); a["index"] = atoi(packedIndex);
                    Req("packed_get", a, [](const Json& r) { readResult = r.get("msg").str(); });
                }
                if (!readResult.empty()) { ui::Gap(6); Heading(readResult.c_str()); }
            }
            ui::EndPanel();
            if (ui::BeginPanel("##packednote", kRight, "NOTES"))
                ui::Caption("A packed value is a flag (or a small number) stored by its number, the index, instead of by a name. It belongs to the chosen character.");
            ui::EndPanel();
        }
        else
        {
            if (ui::BeginPanel("##lst", kLeft, "RUN A LIST"))
            {
                ui::Input("lpath", "Path to the .txt list", statListPath, sizeof statListPath);
                if (ui::Button("Browse...", 130.f))
                {
                    std::string f = BrowseFile("Stat list", "Text (*.txt)\0*.txt\0All files\0*.*\0");
                    if (!f.empty()) SetBuf(statListPath, sizeof statListPath, f);
                }
                SameLine(0, 8.f);
                if (ui::Button("Check list", 130.f))
                {
                    statListText = ReadFile(statListPath);
                    int n = 0, bad = 0;
                    for (const std::string& l : SplitLines(statListText))
                    {
                        std::string t = Trim(l.substr(0, l.find('#')));
                        if (t.empty()) continue;
                        char a[16], b[128], c[64];
                        (sscanf(t.c_str(), "%15s %127s %63s", a, b, c) == 3) ? n++ : bad++;
                    }
                    char buf[128]; snprintf(buf, sizeof buf, "%d writes, %d line(s) not understood. Nothing was written.", n, bad);
                    statListInfo = buf;
                }
                if (!statListInfo.empty()) ui::Caption(statListInfo.c_str(), theme::text);
                ui::Gap(4);
                if (ui::Button("RUN LIST", 0.f, true, false, CanRunChar() && !statListText.empty()))
                    AskThen("Run list", "Writes every line of the list on the chosen character, exactly as written. Use lists from sources you trust.", [] {
                        Json a = Opts(); a["text"] = statListText; a["title"] = "Stat list"; Req("run_list", a);
                    });
            }
            ui::EndPanel();
            if (ui::BeginPanel("##lstfmt", kRight, "FORMAT"))
            {
                PushFont(fonts::sm); PushStyleColor(ImGuiCol_Text, theme::dim);
                TextUnformatted("int    MP_CHAR_ABILITY_1_UNLCK  -1\nbool   MP_SOME_STAT             true\nfloat  MPPLY_SOME_STAT          6.66\npbool  1234                     true\npint   1234                     5\n\nMP_ at the start of a name means the chosen\ncharacter. Any other name is used as typed.\n# starts a comment.");
                PopStyleColor(); PopFont();
            }
            ui::EndPanel();
        }
    }

    // ---- Players ----------------------------------------------------------------------------------
    void RefreshPlayers()
    {
        if (playersInFlight != 0)
            return;                     // a roster read is already on the wire; ignore duplicate timers/clicks
        const int gen = ++playersGeneration;
        playersInFlight = Req("players", Json::Object(), [gen](const Json& r) {
            if (gen != playersGeneration)
                return;                 // stale reply from before a disconnect/reset
            playersInFlight = 0;
            if (!r.get("ok").boolean())
                return;
            players.clear();
            for (const Json& p : r.get("players").a)
                players.push_back({ (int)p.get("index").num(), p.get("name").str(), p.get("vehicle").str(), p.get("local").boolean(),
                    (float)p.get("health").num(), (float)p.get("maxHealth").num(), (float)p.get("distance").num() });
        });
        if (playersInFlight == 0)
            ++playersGeneration;        // send failed, no callback will arrive
    }

    Json ZoneArgs();
    void ReadZonesOnly();

    void CopyCar(bool mine)
    {
        if (pGarageSel < 0)
            return;
        const char* who = mine ? "your car" : "the selected player's car";
        const int garageIndex = pGarageSel;
        AskThen("Copy car to garage", std::string("Copies ") + who + " into the chosen saved garage.", [mine, garageIndex] {
            Json a = ZoneArgs(); a["mine"] = mine; a["player"] = playerSel; a["saved"] = garageIndex;
            Req("players_copy", a, [](const Json& r) {
                copyOk = r.get("ok").boolean();
                copyInfo = r.get("msg").str();
                if (copyInfo.empty())
                    copyInfo = copyOk ? "Copy finished." : "Copy failed.";
                ReadZonesOnly();
            });
        });
    }

    std::string PlayerLabel(int index, const std::string& name)
    {
        std::string label = name.empty() ? "player " + std::to_string(index) : name;
        return label;
    }

    void ForceKill(int target, int killer, std::string targetName, std::string killerName,
                   bool targetLocal, bool killerLocal)
    {
        if (targetName.empty()) targetName = "player " + std::to_string(target);
        if (killerName.empty()) killerName = "player " + std::to_string(killer);
        std::string body;
        if (targetLocal && !killerLocal)
            body = "Kill you and report the death as a kill by " + killerName + "?";
        else if (!targetLocal && !killerLocal)
            body = "Try to credit " + killerName + " for killing " + targetName + "? The victim's " +
                   "console only accepts a hit from the console that sent it, so this is expected " +
                   "to fail.";
        else
            body = "Send a real damage event with " + killerName + " as its source? " + targetName +
                   " dies and the kill is credited to " + killerName + ".";
        AskThen("Force kill", body,
            [target, killer] {
                Json a = Json::Object();
                a["target"] = target;
                a["killer"] = killer;
                Req("players_force_kill", a, nullptr);
            });
    }

    void PagePlayers()
    {
        if (playersAuto && st.game && !st.busy && ImGui::GetTime() > playersNext) { playersNext = ImGui::GetTime() + 3.0; RefreshPlayers(); }
        if (st.game && !st.busy && gSavedInfo.empty() && ImGui::GetTime() > zonesNext) { zonesNext = ImGui::GetTime() + 2.0; ReadZonesOnly(); }
        if (ui::BeginPanel("##players", kTop, "SESSION ROSTER"))
        {
            if (ui::Button("Refresh players", 160.f, true, false, st.game && !st.busy)) { RefreshPlayers(); ReadZonesOnly(); }
            SameLine(0, 14.f);
            BeginGroup(); SetNextItemWidth(260.f); ui::Toggle("Auto refresh (3 s)", &playersAuto); EndGroup();
            ui::Gap(6);
            ui::Input("pname", "Player name spoof (15 ASCII chars max)", playerNameBuf, sizeof playerNameBuf, 280.f);
            if (ui::Button("Set name", 140.f, true, false, CanRun() && playerNameBuf[0] != '\0'))
            {
                Json a = Json::Object();
                a["name"] = std::string(playerNameBuf);
                a["copies"] = playerNameCopies;
                Req("player_name_set", a, [](const Json& r) {
                    if (!r.get("ok").boolean()) return;
                    const std::string n = r.get("name").str();
                    for (PlayerRow& p : players) if (p.local) p.name = n;
                });
            }
            SameLine(0, 14.f);
            BeginGroup(); ui::Toggle("Also update cached copies", &playerNameCopies); EndGroup();
            ui::Gap(4);
            ImDrawList* dl = GetWindowDrawList();
            const ImVec2 p = GetCursorScreenPos();
            const float w = GetContentRegionAvail().x - 8.f;
            const char* heads[] = { "#", "Name", "Health", "Distance", "Vehicle" };
            const float xs[] = { 0.f, 40.f, w * 0.38f, w * 0.52f, w * 0.66f };
            for (int i = 0; i < 5; i++) ui::Text(dl, fonts::sm, p + ImVec2(xs[i] + 8.f, 2.f), ui::Col(theme::dimmer), heads[i]);
            Dummy(ImVec2(1.f, 22.f));
            if (players.empty()) ui::Caption("No players read yet. Connect to the game, be in a session, then press Refresh players.");
            for (const PlayerRow& r : players)
            {
                ImRect bb; ImGuiID id;
                std::string rid = "##pl" + std::to_string(r.index);
                if (!ui::Row(rid.c_str(), 28.f, bb, id)) continue;
                bool hov, held;
                if (ButtonBehavior(bb, id, &hov, &held)) playerSel = r.index;
                const bool sel = playerSel == r.index;
                dl->AddRectFilled(bb.Min, bb.Max, ui::Col(sel ? ui::Mix(theme::panel, theme::accent, 0.22f) : r.local ? ui::Mix(theme::panel, theme::accent, 0.12f) : hov ? theme::field_hi : theme::field, 0.9f), 4.f);
                const float cy = bb.GetCenter().y - fonts::sm->FontSize * 0.5f;
                char idx[16], hp[32], dist[32];
                snprintf(idx, sizeof idx, "%d", r.index);
                snprintf(hp, sizeof hp, "%.0f / %.0f", r.health, r.maxHealth);
                snprintf(dist, sizeof dist, "%.0f m", r.distance);
                ui::Text(dl, fonts::sm, ImVec2(bb.Min.x + xs[0] + 8.f, cy), ui::Col(theme::dim), idx);
                ui::Text(dl, fonts::sm, ImVec2(bb.Min.x + xs[1] + 8.f, cy), ui::Col(r.local ? theme::accent : theme::text), (r.name + (r.local ? "  (you)" : "")).c_str());
                ui::Text(dl, fonts::sm, ImVec2(bb.Min.x + xs[2] + 8.f, cy), ui::Col(theme::text), hp);
                ui::Text(dl, fonts::sm, ImVec2(bb.Min.x + xs[3] + 8.f, cy), ui::Col(theme::text), dist);
                ui::Text(dl, fonts::sm, ImVec2(bb.Min.x + xs[4] + 8.f, cy), ui::Col(theme::dim), r.vehicle.empty() ? "on foot" : r.vehicle.c_str());
            }
        }
        ui::EndPanel();

        if (ui::BeginPanel("##pcopy", kBottom, "PLAYER ACTIONS"))
        {
            const PlayerRow* sp = nullptr;
            const PlayerRow* me = nullptr;
            for (const PlayerRow& r : players) { if (r.index == playerSel) sp = &r; if (r.local) me = &r; }
            const SavedRow* pg = nullptr;
            for (const SavedRow& s : gSaved) if (s.index == pGarageSel) pg = &s;
            const bool pgFree = pg != nullptr && pg->free > 0;
            ui::Caption("Pick a player (or use your own car) and a saved garage with a free slot. The copy is read from the live car and stored in that garage's saved slot.");
            const float lw = GetContentRegionAvail().x - 8.f;
            const float lh = std::max(60.f, GetContentRegionAvail().y - 76.f);
            BeginGroup();
            ui::Caption("Saved garage");
            if (BeginChild("##psaved", ImVec2(lw, lh)))
            {
                if (gSaved.empty()) ui::Caption("No saved garages read yet. Press Refresh players or wait a moment.");
                for (const SavedRow& s : gSaved)
                {
                    char occ[48];
                    if (s.free <= 0) snprintf(occ, sizeof occ, "FULL  %d/%d", s.used, s.size);
                    else snprintf(occ, sizeof occ, "%d free  %d/%d", s.free, s.used, s.size);
                    std::string label = s.name + "##ps" + std::to_string(s.index);
                    if (ui::Selectable(label.c_str(), s.index == pGarageSel, occ) && s.free > 0)
                        pGarageSel = s.index;
                }
            }
            EndChild();
            EndGroup();
            const bool can = CanRun() && pgFree;
            if (ui::Button("Copy selected player's car", 240.f, true, false, can && sp && !sp->vehicle.empty())) CopyCar(false);
            SameLine(0, 8.f);
            if (ui::Button("Copy my car", 150.f, false, false, can && me && !me->vehicle.empty())) CopyCar(true);
            if (!pg)
                ui::Caption("Choose a saved garage above (a full garage cannot receive a copy).");
            else if (!pgFree)
                ui::Caption((pg->name + " is full (" + std::to_string(pg->used) + "/" + std::to_string(pg->size) + "); pick a garage with a free slot.").c_str());
            if (!copyInfo.empty())
            {
                PushStyleColor(ImGuiCol_Text, copyOk ? theme::good : theme::bad);
                TextUnformatted(copyInfo.c_str());
                PopStyleColor();
            }

            // Force one player to kill another. The selected roster row is the victim (sp); the
            // picker chooses the player the kill is credited to (the local player by default).
            SameLine(0, 24.f);
            const PlayerRow* killer = nullptr;
            for (const PlayerRow& r : players)
                if (r.index == killerSel || (killerSel < 0 && r.local)) killer = &r;
            std::string killerPreview = "Force kill as: ";
            killerPreview += killer ? PlayerLabel(killer->index, killer->name) : std::string("choose killer");
            if (killer && killer->local) killerPreview += "  (you)";
            SetNextItemWidth(240.f);
            if (BeginCombo("##pkiller", killerPreview.c_str()))
            {
                for (const PlayerRow& r : players)
                {
                    std::string label = PlayerLabel(r.index, r.name);
                    if (r.local) label += "  (you)";
                    if (Selectable((label + "##pkiller" + std::to_string(r.index)).c_str(), killerSel >= 0 && r.index == killerSel))
                        killerSel = r.index;
                }
                EndCombo();
            }
            SameLine(0, 8.f);
            if (ui::Button("Force kill selected", 190.f, false, true, CanRun() && sp && killer && sp->index != killer->index))
                ForceKill(sp->index, killer->index, sp->name, killer->name, sp->local, killer->local);
        }
        ui::EndPanel();
    }

    // ---- Vehicles ---------------------------------------------------------------------------------
    const ZoneRow* FindZone(const std::string& key)
    {
        for (const ZoneRow& z : gZones) if (z.key == key) return &z;
        return nullptr;
    }

    void ParseGarage(const Json& r, bool pickCurrent)
    {
        gZones.clear(); gSaved.clear();
        for (const Json& z : r.get("zones").a)
            gZones.push_back({ z.get("key").str(), z.get("name").str(), (int)z.get("count").num(), z.get("world").boolean() });
        for (const Json& p : r.get("saved").a)
            gSaved.push_back({ (int)p.get("index").num(), p.get("name").str(), (int)p.get("free").num(),
                (int)p.get("used").num(), (int)p.get("size").num() });
        gSavedInfo = r.get("savedInfo").str();
        gCatalog = r.get("catalog").str();
        const std::string where = r.get("currentName").str();
        char buf[256];
        snprintf(buf, sizeof buf, "%d live vehicles, %d in detected garages. Player %s%s.", (int)r.get("liveCount").num(), (int)r.get("inGarages").num(),
            where.empty() ? "not inside a known garage" : "inside ", where.c_str());
        gInfo = buf;
        const std::string pick = r.get("pick").str();
        if (pickCurrent && !pick.empty() && FindZone(pick)) zoneSel = pick;
        if (!FindZone(zoneSel)) zoneSel = gZones.empty() ? "world" : gZones[0].key;
        bool savedStill = false;
        for (const SavedRow& s : gSaved) if (s.index == savedSel) savedStill = true;
        if (!savedStill) savedSel = -1;
        bool playerGarageStill = false;
        for (const SavedRow& s : gSaved)
            if (s.index == pGarageSel && s.free > 0) playerGarageStill = true;
        if (!playerGarageStill) pGarageSel = -1;
    }

    Json ZoneArgs()
    {
        Json a = Json::Object();
        a["zone"] = zoneSel;
        a["saved"] = savedSel;
        a["showAll"] = showAllZones;
        return a;
    }

    void RefreshVehicles()
    {
        Json a = Json::Object(); a["zone"] = zoneSel;
        Req("veh_list", a, [](const Json& r) {
            if (!r.get("ok").boolean()) return;
            const int keep = vehSel >= 0 && vehSel < (int)gVehs.size() ? gVehs[vehSel].id : -1;
            gVehs.clear(); vehSel = -1;
            for (const Json& v : r.get("vehicles").a)
            {
                VehRow row{ (int)v.get("id").num(), v.get("title").str(), v.get("class").str(), v.get("tip").str(), (float)v.get("distance").num(-1), v.get("stored").boolean() };
                if (row.id == keep) vehSel = (int)gVehs.size();
                gVehs.push_back(row);
            }
            if (editorVehId != -1 && std::none_of(gVehs.begin(), gVehs.end(),
                    [](const VehRow& v) { return v.id == editorVehId; }))
                editorVehId = -1;      // the editor's car is gone; its fields are no longer "that car's"
        });
    }

    void ReadGarage()
    {
        Req("garage_read", ZoneArgs(), [](const Json& r) { ParseGarage(r, true); RefreshVehicles(); });
    }

    void ReadZonesOnly()
    {
        Req("garage_zones", ZoneArgs(), [](const Json& r) { if (r.get("zones").type == Json::Arr) ParseGarage(r, false); });
    }

    // The named performance fields are views of the 49-slot mod table. kPerfFlds order:
    // front wheels, rear wheels, xenon colour, engine, brakes, transmission, suspension, armor.
    const int kPerfSlot[8] = { 23, 24, -1, 11, 12, 13, 15, 16 };

    void SyncPerfFromMods()
    {
        for (int i = 0; i < kPerfCount; i++)
            if (kPerfSlot[i] >= 0) perfVal[i] = modVal[kPerfSlot[i]];
    }

    void SyncModsFromPerf()
    {
        for (int i = 0; i < kPerfCount; i++)
            if (kPerfSlot[i] >= 0) modVal[kPerfSlot[i]] = perfVal[i];
    }

    bool LightCombo(const char* id, const char* caption, int* v, const char* offText, const char* onText)
    {
        ui::Caption(caption);
        SetNextItemWidth(220.f);
        const char* preview = *v < 0 ? "Leave alone" : (*v > 0 ? onText : offText);
        bool changed = false;
        if (BeginCombo(id, preview))
        {
            if (Selectable("Leave alone", *v < 0)) { *v = -1; changed = true; }
            if (Selectable(offText, *v == 0)) { *v = 0; changed = true; }
            if (Selectable(onText, *v == 1)) { *v = 1; changed = true; }
            EndCombo();
        }
        return changed;
    }

    // withLights is only true for the Lights tab: the light states are one-shot overrides, so
    // creating a car or storing one in a garage never carries them.
    Json SettingsJson(const char* plate, bool withLights = false)
    {
        SyncModsFromPerf();
        // The three toggles are mod slots 18 / 20 / 22, so they follow the check boxes.
        modVal[18] = vbTurbo ? 1 : 0;
        modVal[20] = vbTyreSmoke ? 1 : 0;
        modVal[22] = vbXenon ? 1 : 0;
        Json s = Json::Object();
        for (int i = 0; i < kColourCount; i++) s[kColourFlds[i].key] = colourVal[i];
        for (int i = 0; i < kPerfCount; i++) s[kPerfFlds[i].key] = perfVal[i];
        s["Plate"] = std::string(plate);
        s["WheelType"] = wheelType;
        s["WindowTint"] = windowTint;
        s["UseCustomPrimary"] = vbCustomPrimary;
        s["UseCustomSecondary"] = vbCustomSecondary;
        s["Turbo"] = modVal[18] > 0;
        s["Xenon"] = modVal[22] > 0;
        s["TyreSmoke"] = modVal[20] > 0;
        s["CustomTyres"] = vbCustomTyres;
        s["BulletproofTyres"] = bulletproofTyres;
        if (withLights)
        {
            s["BrakeLights"] = vbBrakeLights;
            s["IndicatorLights"] = vbIndicators;
            s["Handbrake"] = vbHandbrake;
            s["Lights"] = vbLights;
            s["FullBeam"] = vbFullBeam;
        }
        s["WriteModKit"] = vbWriteKit;

        Json mods = Json::Array();
        for (int i = 0; i < 49; i++) mods.push(Json(modVal[i]));
        s["Mods"] = mods;

        if (vbWriteNeon)
        {
            Json neon = Json::Array();
            for (int i = 0; i < 4; i++) neon.push(Json(vbNeon[i]));
            s["NeonOn"] = neon;
            s["NeonR"] = neonR;
            s["NeonG"] = neonG;
            s["NeonB"] = neonB;
            s["WriteNeon"] = true;
        }
        return s;
    }

    void FillSettings(const Json& s)
    {
        for (int i = 0; i < kColourCount; i++) colourVal[i] = (int)s.get(kColourFlds[i].key).num(kColourFlds[i].def);
        for (int i = 0; i < kPerfCount; i++) perfVal[i] = (int)s.get(kPerfFlds[i].key).num(kPerfFlds[i].def);
        SetBuf(plateBuf, sizeof plateBuf, s.get("Plate").str());
        wheelType = std::clamp((int)s.get("WheelType").num(), 0, 11);
        windowTint = std::clamp((int)s.get("WindowTint").num(), 0, 6);
        vbCustomPrimary = s.get("UseCustomPrimary").boolean();
        vbCustomSecondary = s.get("UseCustomSecondary").boolean();
        vbWriteKit = s.get("WriteModKit").boolean();
        vbCustomTyres = s.get("CustomTyres").boolean();
        bulletproofTyres = (int)s.get("BulletproofTyres").num(-1);
        if (bulletproofTyres != 0 && bulletproofTyres != 1) bulletproofTyres = -1;
        vbBrakeLights = (int)s.get("BrakeLights").num(-1);
        vbIndicators = (int)s.get("IndicatorLights").num(-1);
        vbHandbrake = (int)s.get("Handbrake").num(-1);
        vbLights = (int)s.get("Lights").num(-1);
        vbFullBeam = (int)s.get("FullBeam").num(-1);

        // The 49-slot mod table; the named Turbo/Xenon/TyreSmoke flags mirror slots 18/20/22.
        const Json& mods = s.get("Mods");
        if (mods.type == Json::Arr)
        {
            for (int i = 0; i < 49 && i < (int)mods.a.size(); i++)
                modVal[i] = (int)mods.a[i].num();
        }
        else
        {
            for (int i = 0; i < 49; i++) modVal[i] = 0;
        }
        const Json& counts = s.get("ModCounts");
        if (counts.type == Json::Arr)
        {
            for (int i = 0; i < 49; i++) modCounts[i] = 0;
            for (int i = 0; i < 49 && i < (int)counts.a.size(); i++)
                modCounts[i] = (int)counts.a[i].num();
        }
        else
        {
            for (int i = 0; i < 49; i++) modCounts[i] = 0;   // stored car / no counts: keep the table, no options
        }

        if (mods.type == Json::Arr) SyncPerfFromMods();
        else SyncModsFromPerf();

        vbTurbo = modVal[18] > 0;
        vbXenon = modVal[22] > 0;
        vbTyreSmoke = modVal[20] > 0;
        if (mods.type != Json::Arr)
        {
            vbTurbo = s.get("Turbo").boolean();
            vbXenon = s.get("Xenon").boolean();
            vbTyreSmoke = s.get("TyreSmoke").boolean();
            if (vbTurbo) modVal[18] = 1;
            if (vbXenon) modVal[22] = 1;
            if (vbTyreSmoke) modVal[20] = 1;
        }

        vbWriteNeon = s.get("WriteNeon").boolean();
        const Json& neon = s.get("NeonOn");
        if (neon.type == Json::Arr)
            for (int i = 0; i < 4 && i < (int)neon.a.size(); i++) vbNeon[i] = neon.a[i].boolean();
        neonR = (int)s.get("NeonR").num(neonR);
        neonG = (int)s.get("NeonG").num(neonG);
        neonB = (int)s.get("NeonB").num(neonB);
    }

    void ResetSettings()
    {
        for (int i = 0; i < kColourCount; i++) colourVal[i] = kColourFlds[i].def;
        for (int i = 0; i < kPerfCount; i++) perfVal[i] = kPerfFlds[i].def;
        plateBuf[0] = 0; wheelType = windowTint = 0;
        vbCustomPrimary = vbCustomSecondary = vbTurbo = vbXenon = false;
        for (int i = 0; i < 49; i++) { modVal[i] = 0; modCounts[i] = 0; }
        vbTyreSmoke = vbCustomTyres = vbWriteNeon = false;
        bulletproofTyres = -1;
        for (int i = 0; i < 4; i++) vbNeon[i] = false;
        neonR = 255; neonG = 0; neonB = 255;
    }

    void FieldGrid(const Fld* f, int count, int* vals, int perRow)
    {
        for (int i = 0; i < count; i++)
        {
            if (i % perRow) SameLine(0, 12.f);
            BeginGroup();
            ui::Caption(f[i].label);
            ui::InputInt(f[i].key, &vals[i], 100.f);
            vals[i] = std::clamp(vals[i], f[i].lo, f[i].hi);
            EndGroup();
        }
    }

    // One LSC slot: label + combo of the options the car actually offers.
    void ModRow(int slot)
    {
        int count = modCounts[slot];
        const int value = modVal[slot];
        if (count <= 0 && value <= 0)
            return;                          // no such slot on this car and nothing fitted
        if (count < value + 1)
            count = value + 1;               // keep the fitted option selectable without counts

        char preview[48];
        if (value < 0) snprintf(preview, sizeof preview, "None");
        else if (value == 0) snprintf(preview, sizeof preview, "Stock");
        else snprintf(preview, sizeof preview, "Option %d of %d", value + 1, count);

        char id[32];
        snprintf(id, sizeof id, "##mod%d", slot);
        TextUnformatted(kModNames[slot]);
        SameLine(140.f);
        SetNextItemWidth(170.f);
        if (BeginCombo(id, preview))
        {
            if (Selectable("None (remove)", value < 0)) modVal[slot] = -1;
            if (Selectable("Stock", value == 0)) modVal[slot] = 0;
            for (int i = 1; i < count; i++)
            {
                char label[64];
                snprintf(label, sizeof label, "Option %d##o%d", i + 1, i);
                if (Selectable(label, value == i)) modVal[slot] = i;
            }
            EndCombo();
        }
    }

    bool HaveVeh() { return vehSel >= 0 && vehSel < (int)gVehs.size(); }
    bool LiveVeh() { return HaveVeh() && !gVehs[vehSel].stored; }

    // ---- Auto-dump --------------------------------------------------------------------------------
    // One string of native names per editor field, matching kColourFlds[] / kPerfFlds[].
    // Addresses are eboot RVAs from gtadump (GTA V CUSA00411 1.57); add image base 0x400000 to use
    // them as PS4 addresses.
    const char* const kColNat[] = {     // kColourFlds order
        "SET_VEHICLE_COLOURS 0xB1C8B0 (c1) | GET_VEHICLE_COLOURS 0xB1D970",
        "SET_VEHICLE_COLOURS 0xB1C8B0 (c2) | GET_VEHICLE_COLOURS 0xB1D970",
        "SET_VEHICLE_EXTRA_COLOURS 0xB22180 (pearl) | GET_VEHICLE_EXTRA_COLOURS 0xB22220; alt: EXTRA_COLOUR_5 0xB22280 / 0xB222F0",
        "SET_VEHICLE_EXTRA_COLOURS 0xB22180 (wheel) | GET_VEHICLE_EXTRA_COLOURS 0xB22220",
        "SET_VEHICLE_EXTRA_COLOUR_6 0xB22340 (interior) | GET_VEHICLE_EXTRA_COLOUR_6 0xB223B0",
        "SET_VEHICLE_EXTRA_COLOUR_6 0xB22340 (dash) | GET_VEHICLE_EXTRA_COLOURS 0xB22220",
        "SET_VEHICLE_LIVERY 0xB23B80 | GET_VEHICLE_LIVERY 0xB23BE0 (count: GET_VEHICLE_LIVERY_COUNT 0xB23C40)",
        "SET_VEHICLE_MOD_KIT 0xB26830 | GET_VEHICLE_MOD_KIT 0xB268A0 (kits: GET_NUM_MOD_KITS 0xB267D0)",
        "SET_VEHICLE_NUMBER_PLATE_TEXT_INDEX 0xB1F300 | GET_VEHICLE_NUMBER_PLATE_TEXT_INDEX 0xB1F350",
        "SET_VEHICLE_CUSTOM_PRIMARY_COLOUR 0xB1CAA0 | GET_VEHICLE_CUSTOM_PRIMARY_COLOUR 0xB1CB70",
        "SET_VEHICLE_CUSTOM_PRIMARY_COLOUR 0xB1CAA0 | GET_VEHICLE_CUSTOM_PRIMARY_COLOUR 0xB1CB70",
        "SET_VEHICLE_CUSTOM_PRIMARY_COLOUR 0xB1CAA0 | GET_VEHICLE_CUSTOM_PRIMARY_COLOUR 0xB1CB70",
        "SET_VEHICLE_CUSTOM_SECONDARY_COLOUR 0xB1CCA0 | GET_VEHICLE_CUSTOM_SECONDARY_COLOUR 0xB1CD70",
        "SET_VEHICLE_CUSTOM_SECONDARY_COLOUR 0xB1CCA0 | GET_VEHICLE_CUSTOM_SECONDARY_COLOUR 0xB1CD70",
        "SET_VEHICLE_CUSTOM_SECONDARY_COLOUR 0xB1CCA0 | GET_VEHICLE_CUSTOM_SECONDARY_COLOUR 0xB1CD70",
        "SET_VEHICLE_TYRE_SMOKE_COLOR 0xB27810 | GET_VEHICLE_TYRE_SMOKE_COLOR 0xB27870",
        "SET_VEHICLE_TYRE_SMOKE_COLOR 0xB27810 | GET_VEHICLE_TYRE_SMOKE_COLOR 0xB27870",
        "SET_VEHICLE_TYRE_SMOKE_COLOR 0xB27810 | GET_VEHICLE_TYRE_SMOKE_COLOR 0xB27870",
    };
    const char* const kPerfNat[] = {    // kPerfFlds order
        "SET_VEHICLE_MOD 0xB26F80 (slot 23) | GET_VEHICLE_MOD 0xB27060; wheel type: SET_VEHICLE_WHEEL_TYPE 0xB269D0",
        "SET_VEHICLE_MOD 0xB26F80 (slot 24) | GET_VEHICLE_MOD 0xB27060",
        "SET_VEHICLE_XENON_LIGHT_COLOR_INDEX 0xB21940 | GET_VEHICLE_XENON_LIGHT_COLOR_INDEX 0xB21990",
        "SET_VEHICLE_MOD 0xB26F80 (slot 11) | GET_VEHICLE_MOD 0xB27060",
        "SET_VEHICLE_MOD 0xB26F80 (slot 12) | GET_VEHICLE_MOD 0xB27060",
        "SET_VEHICLE_MOD 0xB26F80 (slot 13) | GET_VEHICLE_MOD 0xB27060",
        "SET_VEHICLE_MOD 0xB26F80 (slot 15) | GET_VEHICLE_MOD 0xB27060",
        "SET_VEHICLE_MOD 0xB26F80 (slot 16) | GET_VEHICLE_MOD 0xB27060",
    };

    std::string DumpVal(const char* label, const std::string& value, const char* natives)
    {
        char buf[420];
        snprintf(buf, sizeof buf, "  %-20s %-9s %s", label, value.c_str(), natives);
        buf[sizeof buf - 1] = 0;
        return std::string(buf) + "\n";
    }

    std::string DumpVal(const char* label, int value, const char* natives) { return DumpVal(label, std::to_string(value), natives); }

    // Composes the whole dump text from the settings that veh_read just put into the editor.
    std::string BuildDump(const Json& info)
    {
        const std::string dash(72, '-');
        std::string s = "ARISE VEHICLE DUMP  -  GTA V Online 1.57 (PS5)\n" + dash + "\n";

        s += "\nIDENTITY\n" + dash + "\n";
        s += DumpVal("Model (code)", info.get("model").str(), "fixed when spawned (CREATE_VEHICLE hash)");
        s += DumpVal("Display name", info.get("display").str(), "shipped catalog (gtadump_vehicles)");
        s += DumpVal("Class", info.get("class").str(), "shipped catalog");
        s += DumpVal("Model hash", info.get("hash").str(), "use with CREATE_VEHICLE / IS_MODEL_IN_CDIMAGE");
        s += DumpVal("Manufacturer", info.get("manufacturer").str(), "shipped catalog");
        s += DumpVal("Type", info.get("type").str(), "shipped catalog");
        s += DumpVal("Garage", info.get("garage").str(), "the saved garage the car sits in");

        s += "\nCOLOURS\n" + dash + "\n";
        for (int i = 0; i < kColourCount; i++)
        {
            const char* natives = kColNat[i];
            if (i == 0) natives = "SET_VEHICLE_COLOURS 0xB1C8B0 (c1) / SET_VEHICLE_CUSTOM_PRIMARY_COLOUR 0xB1CAA0 if RGB | GET_VEHICLE_COLOURS 0xB1D970";
            if (i == 1) natives = "SET_VEHICLE_COLOURS 0xB1C8B0 (c2) / SET_VEHICLE_CUSTOM_SECONDARY_COLOUR 0xB1CCA0 if RGB | GET_VEHICLE_COLOURS 0xB1D970";
            s += DumpVal(kColourFlds[i].label, colourVal[i], natives);
        }
        s += DumpVal("Paint finish", "metallic/..", "SET_VEHICLE_MOD_COLOR_1 0xB26B10 / GET_VEHICLE_MOD_COLOR_1 0xB26C30; COLOR_2 0xB26BA0 / 0xB26CE0");

        s += "\nPLATE, WHEELS, WINDOWS & PERFORMANCE\n" + dash + "\n";
        s += DumpVal("Plate text", std::string(plateBuf).empty() ? "(empty)" : std::string("\"") + plateBuf + "\"",
            "SET_VEHICLE_NUMBER_PLATE_TEXT 0xB1F230 | GET_VEHICLE_NUMBER_PLATE_TEXT 0xB1F280");
        for (int i = 0; i < kPerfCount; i++)
        {
            s += DumpVal(kPerfFlds[i].label, perfVal[i], kPerfNat[i]);
            if (i == 1) s += DumpVal("Wheel type", kWheelTypes[wheelType], "SET_VEHICLE_WHEEL_TYPE 0xB269D0 | GET_VEHICLE_WHEEL_TYPE 0xB26970");
            if (i == 2) s += DumpVal("Window tint", kTints[windowTint], "SET_VEHICLE_WINDOW_TINT 0xB278E0 | GET_VEHICLE_WINDOW_TINT 0xB27930");
        }
        s += DumpVal("Turbo", vbTurbo ? "on" : "off", "TOGGLE_VEHICLE_MOD 0xB27380 (mod 18) | IS_TOGGLE_MOD_ON 0xB27410");
        s += DumpVal("Xenon lights", vbXenon ? "on" : "off", "TOGGLE_VEHICLE_MOD 0xB27380 (mod 22) | IS_TOGGLE_MOD_ON 0xB27410");
        s += DumpVal("Tyre smoke", vbTyreSmoke ? "on" : "off", "TOGGLE_VEHICLE_MOD 0xB27380 (mod 20) | IS_TOGGLE_MOD_ON 0xB27410");
        s += DumpVal("Custom tyres", vbCustomTyres ? "yes" : "no", "4th argument of SET_VEHICLE_MOD 0xB26F80 (slots 23/24)");
        s += DumpVal("Bulletproof tyres", bulletproofTyres < 0 ? "leave alone" : (bulletproofTyres > 0 ? "yes" : "no"),
            "SET_VEHICLE_TYRES_CAN_BURST 0xB1E400");
        s += DumpVal("Neon lights", vbNeon[0] || vbNeon[1] || vbNeon[2] || vbNeon[3] ? "on" : "off",
            "SET_VEHICLE_NEON_ENABLED 0xB2B360 | GET_VEHICLE_NEON_ENABLED 0xB2B410");
        s += DumpVal("Neon colour", std::to_string(neonR) + ", " + std::to_string(neonG) + ", " + std::to_string(neonB),
            "SET_VEHICLE_NEON_COLOUR 0xB2B190 | GET_VEHICLE_NEON_COLOUR 0xB2B2E0");
        s += DumpVal("Mod kit write", vbWriteKit ? "yes" : "no", "applies ModKit via SET_VEHICLE_MOD_KIT 0xB26830");

        s += "\nMODS (every LSC slot the car has)\n" + dash + "\n";
        int modRows = 0;
        for (int slot = 0; slot < 49; slot++)
        {
            if (modCounts[slot] <= 0 && modVal[slot] <= 0) continue;
            char value[64];
            if (modVal[slot] < 0) snprintf(value, sizeof value, "none");
            else snprintf(value, sizeof value, "%d of %d", modVal[slot], modCounts[slot] > 0 ? modCounts[slot] - 1 : modVal[slot]);
            s += DumpVal(kModNames[slot], value, slot < 49 ? "SET_VEHICLE_MOD 0xB26F80 | GET_VEHICLE_MOD 0xB27060" : "");
            modRows++;
        }
        if (modRows == 0) s += "  (no slots reported)\n";

        s += "\nLIGHT STATES\n" + dash + "\n";
        s += DumpVal("Brake lights", vbBrakeLights < 0 ? "leave alone" : (vbBrakeLights > 0 ? "on" : "off"), "SET_VEHICLE_BRAKE_LIGHTS 0xB25430");
        s += DumpVal("Indicator lights", vbIndicators < 0 ? "leave alone" : (vbIndicators > 0 ? "on" : "off"), "SET_VEHICLE_INDICATOR_LIGHTS 0xB25320 (side 0 left / 1 right)");
        s += DumpVal("Handbrake", vbHandbrake < 0 ? "leave alone" : (vbHandbrake > 0 ? "on" : "off"), "SET_VEHICLE_HANDBRAKE 0xB25530");
        s += DumpVal("Headlights", vbLights < 0 ? "leave alone" : (vbLights == 0 ? "normal" : (vbLights == 1 ? "forced off" : "forced on")), "SET_VEHICLE_LIGHTS 0xB1E950 (0 normal / 1 off / 2 on)");
        s += DumpVal("Full beam", vbFullBeam < 0 ? "leave alone" : (vbFullBeam > 0 ? "on" : "off"), "SET_VEHICLE_FULLBEAM 0xB1C950");

        s += "\nMORE (editable with these natives; not editor fields yet)\n" + dash + "\n";
        s += DumpVal("Mod slot names / counts", "per slot", "GET_NUM_VEHICLE_MODS 0xB27210 | GET_MOD_SLOT_NAME 0xB27540");
        s += DumpVal("Forward speed (live)", "m/s", "SET_VEHICLE_FORWARD_SPEED 0xB1DC20 (temporary, live only)");
        s += DumpVal("Extra pearl/dash", "colour", "SET_VEHICLE_EXTRA_COLOUR_5 0xB22280, EXTRA_COLOUR_6 0xB22340 | GET 0xB222F0, 0xB223B0");
        s += "\n" + dash + "\n";
        s += "Addresses are eboot RVAs from gtadump (GTA V CUSA00411 1.57); add image base 0x400000\n";
        s += "to use them as PS5 process addresses. Stored (garaged but not spawned) cars can be\n";
        s += "read here, but writes only land on live vehicles.\n";
        return s;
    }

    void DumpSelected()
    {
        if (!HaveVeh()) return;
        const int vid = gVehs[vehSel].id;                 // captured: the selection can change while the reply travels
        const std::string title = std::to_string(vehSel + 1) + "  " + gVehs[vehSel].title;
        Json a = Json::Object(); a["vehicle"] = vid;
        Req("veh_read", a, [vid, title](const Json& r) {
            if (!r.get("ok").boolean())
            {
                dumpHead = title;
                dumpText = "Read failed: " + r.get("msg").str() + "\n";
                dumpVehId = -1;
                return;
            }
            FillSettings(r.get("settings"));
            dumpHead = title;
            dumpText = BuildDump(r.get("info"));
            dumpVehId = vid;
        });
    }


    void VehicleReadSelected()
    {
        const int vid = gVehs[vehSel].id;
        Json a = Json::Object(); a["vehicle"] = vid;
        Req("veh_read", a, [vid](const Json& r) {
            if (!r.get("ok").boolean()) return;
            FillSettings(r.get("settings"));
            editorVehId = vid;          // the editor now describes this car, not the previous one
        });
    }

    void PageVehicles()
    {
        static const char* secs[] = { "Garage", "Editor", "Create", "Lights", "Dump" };
        ui::Pills(secs, 5, &vehSection);
        const bool can = CanRun();
        const ZoneRow* zone = FindZone(zoneSel);

        if (vehSection == 0)
        {
            if (ui::BeginPanel("##gar", kLeft, "GARAGES"))
            {
                if (ui::Button("Read garage", 150.f, true, false, can)) ReadGarage();
                ui::Toggle("Show all garage zones", &showAllZones);
                ui::Caption(gInfo.c_str());
                ui::Gap(2);
                if (BeginChild("##zonelist", ImVec2(0, 0)))
                {
                    if (gZones.empty()) ui::Caption("No garages read yet.");
                    for (const ZoneRow& z : gZones)
                    {
                        char cnt[24]; snprintf(cnt, sizeof cnt, "%d", z.count);
                        if (ui::Selectable((z.name + "##" + z.key).c_str(), z.key == zoneSel, cnt)) { zoneSel = z.key; vehSel = -1; RefreshVehicles(); }
                    }
                }
                EndChild();
            }
            ui::EndPanel();

            std::string title = std::string("VEHICLES") + (zone ? "  -  " + zone->name : "");
            if (ui::BeginPanel("##vehs", kRight, title.c_str()))
            {
                const float h = std::max(80.f, GetContentRegionAvail().y - 150.f);
                if (BeginChild("##vehlist", ImVec2(0, h)))
                {
                    if (gVehs.empty()) ui::Caption("No vehicles in this view. Press Read garage.");
                    for (int i = 0; i < (int)gVehs.size(); i++)
                    {
                        const VehRow& v = gVehs[i];
                        char right[64];
                        if (v.stored) snprintf(right, sizeof right, "stored");
                        else if (v.dist >= 0) snprintf(right, sizeof right, "%s  %.0f m", v.cls.c_str(), v.dist);
                        else snprintf(right, sizeof right, "%s", v.cls.c_str());
                        if (ui::Selectable((std::to_string(i + 1) + "  " + v.title + "##v" + std::to_string(v.id)).c_str(), i == vehSel, right))
                        {
                            vehSel = i;
                            // Load the car straight into the editor: an apply must never send the
                            // previous car's values (or the defaults) to the newly picked one.
                            if (can) VehicleReadSelected();
                        }
                    }
                }
                EndChild();
                ui::Gap(2);
                if (ui::Button("Read into editor", 170.f, false, false, can && HaveVeh())) { VehicleReadSelected(); vehSection = 1; }
                SameLine(0, 8.f);
                if (ui::Button("Duplicate here", 150.f, false, false, can && HaveVeh()))
                {
                    const int vid = gVehs[vehSel].id;                 // captured: the list can change while the ask dialog is up
                    const std::string title = gVehs[vehSel].title;
                    const bool stored = gVehs[vehSel].stored;
                    AskThen("Duplicate vehicle", stored
                        ? "Creates a copy of " + title + " in the same garage."
                        : "Creates a copy of " + title + " next to you.", [vid] {
                        Json a = ZoneArgs(); a["vehicle"] = vid;
                        Req("veh_duplicate", a, [](const Json&) { RefreshVehicles(); ReadZonesOnly(); });
                    });
                }
                SameLine(0, 8.f);
                if (ui::Button("Delete", 100.f, false, true, can && HaveVeh()))
                {
                    const int vid = gVehs[vehSel].id;
                    const std::string title = gVehs[vehSel].title;
                    const bool stored = gVehs[vehSel].stored;
                    AskThen("Delete vehicle", stored
                        ? "Deletes the saved car " + title + " from the garage data."
                        : "Deletes the live vehicle " + title + ". The cloud save is not touched.", [vid] {
                        Json a = Json::Object(); a["vehicle"] = vid;
                        Req("veh_delete", a, [](const Json&) { RefreshVehicles(); ReadZonesOnly(); });
                    });
                }
                const bool hasList = !gVehs.empty();
                if (ui::Button("Export pack...", 170.f, false, false, can && hasList))
                {
                    std::string f = BrowseSave("Export garage pack", "Vehicle pack (*.pack)\0*.pack\0All files\0*.*\0", "garage.pack", "pack");
                    if (!f.empty()) { Json a = ZoneArgs(); a["path"] = f; Req("pack_export", a); }
                }
                SameLine(0, 8.f);
                if (ui::Button("Inject pack...", 150.f, false, false, can && zone && !zone->world))
                {
                    std::string f = BrowseFile("Inject vehicle pack", "Vehicle pack\0*.pack;*.txt\0All files\0*.*\0");
                    if (!f.empty())
                        AskThen("Inject pack", "Replaces the cars of the selected garage with the cars from the pack. Each car is written straight into the garage data, so no car is spawned next to you.", [f] {
                            Json a = ZoneArgs(); a["path"] = f;
                            Req("pack_inject", a, [](const Json&) { ReadZonesOnly(); RefreshVehicles(); });
                        });
                }
                ui::Gap(2);
                ui::Caption(HaveVeh() && !gVehs[vehSel].tip.empty() ? gVehs[vehSel].tip.c_str() : "Pick a garage on the left, then read, edit, duplicate or move its cars.", theme::dimmer);
            }
            ui::EndPanel();
        }
        else if (vehSection == 1)
        {
            if (ui::BeginPanel("##vcol", kA, "COLOURS"))
            {
                FieldGrid(kColourFlds, kColourCount, colourVal, 2);
                ui::Toggle("Use custom primary (Custom 1 RGB)", &vbCustomPrimary);
                ui::Toggle("Use custom secondary (Custom 2 RGB)", &vbCustomSecondary);
                ui::Caption("0-160 = game colour index. RGB applies a custom paint.", theme::dimmer);
            }
            ui::EndPanel();

            if (ui::BeginPanel("##vmods", kB, "MODIFICATIONS (LSC SLOTS)"))
            {
                if (!HaveVeh()) ui::Caption("Select a vehicle on the Garage tab.", theme::dim);
                else
                {
                    int shown = 0;
                    for (int slot = 0; slot < 49; slot++)
                    {
                        if (modCounts[slot] <= 0 && modVal[slot] <= 0) continue;
                        ModRow(slot);
                        shown++;
                    }
                    if (shown == 0)
                        ui::Caption("This car reports no mod slots. Press Read if the editor is empty.", theme::dim);
                }
                ui::Caption("Every slot the car has: spoilers, bumpers, horn, seats, trim, livery, ...", theme::dimmer);
            }
            ui::EndPanel();

            if (ui::BeginPanel("##vperf", kC, "WHEELS, WINDOWS & TYRES"))
            {
                ui::Input("plate", "Plate (8 characters)", plateBuf, 9, 200.f);
                ui::Caption("Wheel type");
                SetNextItemWidth(220.f);
                if (BeginCombo("##wt", kWheelTypes[wheelType])) { for (int i = 0; i < 12; i++) if (Selectable(kWheelTypes[i], i == wheelType)) wheelType = i; EndCombo(); }
                ui::Caption("Window tint");
                SetNextItemWidth(220.f);
                if (BeginCombo("##tint", kTints[windowTint])) { for (int i = 0; i < 7; i++) if (Selectable(kTints[i], i == windowTint)) windowTint = i; EndCombo(); }

                ui::Caption("Headlights (xenon colour)");
                SetNextItemWidth(220.f);
                {
                    const int xenon = perfVal[2];
                    const char* preview = xenon >= 0 && xenon < 13 ? kHeadlights[xenon] : "Off / stock";
                    if (BeginCombo("##head", preview))
                    {
                        if (Selectable("Off / stock", xenon < 0)) perfVal[2] = -1;
                        for (int i = 0; i < 13; i++)
                        {
                            char label[64];
                            snprintf(label, sizeof label, "%s##h%d", kHeadlights[i], i);
                            if (Selectable(label, xenon == i)) perfVal[2] = i;
                        }
                        EndCombo();
                    }
                }

                ui::Toggle("Turbo (mod 18)", &vbTurbo);
                ui::Toggle("Xenon lights (mod 22)", &vbXenon);
                ui::Toggle("Tyre smoke (mod 20)", &vbTyreSmoke);
                ui::Toggle("Custom tyres (white lettering)", &vbCustomTyres);
                ui::Caption("Tyres cannot burst (bulletproof)");
                SetNextItemWidth(220.f);
                {
                    const char* preview = bulletproofTyres < 0 ? "Leave alone" : (bulletproofTyres > 0 ? "Bulletproof" : "Normal tyres");
                    if (BeginCombo("##bpt", preview))
                    {
                        if (Selectable("Leave alone", bulletproofTyres < 0)) bulletproofTyres = -1;
                        if (Selectable("Normal tyres", bulletproofTyres == 0)) bulletproofTyres = 0;
                        if (Selectable("Bulletproof", bulletproofTyres == 1)) bulletproofTyres = 1;
                        EndCombo();
                    }
                }
                ui::Caption("Tyre smoke colour (Smoke R/G/B) is set under Colours.", theme::dimmer);
            }
            ui::EndPanel();

            if (ui::BeginPanel("##vneon", kD, "NEON, MOD KIT & APPLY"))
            {
                ui::Caption("Neon lights");
                if (ui::Toggle("Left", &vbNeon[0])) vbWriteNeon = true;
                if (ui::Toggle("Right", &vbNeon[1])) vbWriteNeon = true;
                if (ui::Toggle("Front", &vbNeon[2])) vbWriteNeon = true;
                if (ui::Toggle("Back", &vbNeon[3])) vbWriteNeon = true;

                const bool neonOn = vbNeon[0] || vbNeon[1] || vbNeon[2] || vbNeon[3];
                ui::Caption(neonOn ? "Neon colour (R, G, B)" : "Neon colour (R, G, B) - turn a light on to write it", theme::dim);
                BeginGroup();
                ui::InputInt("##nr", &neonR, 80.f);
                SameLine(0, 6.f);
                ui::InputInt("##ng", &neonG, 80.f);
                SameLine(0, 6.f);
                ui::InputInt("##nb", &neonB, 80.f);
                EndGroup();
                neonR = std::clamp(neonR, 0, 255); neonG = std::clamp(neonG, 0, 255); neonB = std::clamp(neonB, 0, 255);
                ui::Toggle("Write neon values", &vbWriteNeon);

                ui::Gap(2);
                ui::Toggle("Write mod kit value (0 = stock)", &vbWriteKit);
                ui::Gap(4);
                if (!HaveVeh())
                    ui::Caption("Select a vehicle on the Garage tab.", theme::text);
                else if (editorVehId != gVehs[vehSel].id)
                    ui::Caption(("The editor does not hold " + gVehs[vehSel].title + " yet - press Read first.").c_str(), theme::warn);
                else
                    ui::Caption(("Editing: " + gVehs[vehSel].title).c_str(), theme::text);
                if (ui::Button("Read", 90.f, false, false, can && HaveVeh())) VehicleReadSelected();
                SameLine(0, 8.f);
                if (ui::Button("Apply to selected", 170.f, true, false, can && HaveVeh()))
                {
                    const int vid = gVehs[vehSel].id;                 // captured: the list can change while the ask dialog is up
                    const std::string title = gVehs[vehSel].title;
                    const bool stored = gVehs[vehSel].stored;
                    AskThen("Apply to vehicle", (stored
                        ? "Saves exactly the editor values into the garage entry of "
                        : "Writes exactly the editor values to ") + title + ".", [vid] {
                        Json a = Json::Object(); a["vehicle"] = vid; a["settings"] = SettingsJson(plateBuf);
                        Req("veh_apply", a, [vid](const Json& r) {
                            Toast_(r.get("msg").str(), r.get("ok").boolean() ? theme::good : theme::bad);
                            if (r.get("ok").boolean()) editorVehId = vid;
                        });
                    });
                }
                SameLine(0, 8.f);
                if (ui::Button("Apply to all", 130.f, false, false, can && !gVehs.empty()))
                {
                    const std::string zsel = zoneSel;                 // captured: the garage list can change while the dialog is up
                    AskThen("Apply to all", "Writes the editor values to every car in the selected garage (parked cars are saved in the garage data).", [zsel] {
                        Json a = Json::Object(); a["zone"] = zsel; a["settings"] = SettingsJson(plateBuf);
                        Req("veh_apply_all", a, [](const Json& r) {
                            Toast_(r.get("msg").str(), r.get("ok").boolean() ? theme::good : theme::bad);
                            RefreshVehicles();
                        });
                    });
                }
                SameLine(0, 8.f);
                if (ui::Button("Reset", 90.f)) ResetSettings();
            }
            ui::EndPanel();
        }
        else if (vehSection == 2)
        {
            if (!datasets[0].loaded) LoadDataset(datasets[0]);
            const DataSet& ds = datasets[0];
            if (ui::BeginPanel("##vmodel", kLeft, "MODEL"))
            {
                if (!ds.error.empty()) ui::Caption(ds.error.c_str(), theme::bad);   // catalog failed to ship: say so instead of failing silently
                else if (!ds.loaded || ds.rows.empty()) ui::Caption("Vehicle catalog not loaded.", theme::bad);
                ui::Input("msearch", nullptr, modelSearch, sizeof modelSearch);
                const std::string needle = Lower(modelSearch);
                std::vector<const DataRow*> shown;
                for (const DataRow& r : ds.rows) if (needle.empty() || r.hay.find(needle) != std::string::npos) shown.push_back(&r);
                if (BeginChild("##mlist", ImVec2(0, 0)))
                {
                    ImGuiListClipper clip;
                    clip.Begin((int)shown.size(), 28.f);
                    while (clip.Step())
                        for (int i = clip.DisplayStart; i < clip.DisplayEnd; i++)
                        {
                            const DataRow& r = *shown[i];
                            if (ui::Selectable((r.name + "##m" + std::to_string(i)).c_str(), r.name == modelSel, r.display.c_str())) modelSel = r.name;
                        }
                }
                EndChild();
            }
            ui::EndPanel();
            if (ui::BeginPanel("##vadd", kRight, "ADD VEHICLE"))
            {
                ui::LabelValue("Model", modelSel.empty() ? "< pick a model on the left" : modelSel.c_str(), modelSel.empty() ? theme::dimmer : theme::accent);
                ui::Input("cplate", "Plate (8 characters, optional)", createPlate, 9, 200.f);
                ui::Caption(("Colours, wheels and mods come from the Editor tab. Garage: " + std::string(zone ? zone->name : "none") + ".").c_str());
                ui::Gap(4);
                const std::string model = modelSel;               // captured: a click on the left can change it while the dialog is up
                const bool ready = can && !modelSel.empty() && ds.error.empty() && !ds.rows.empty();
                if (ui::Button("Create in selected garage", 0.f, true, false, ready))
                    AskThen("Create vehicle", "Adds " + model + " to the selected garage's saved cars. It is not spawned, so it will not appear next to you.", [model] {
                        Json a = ZoneArgs(); a["model"] = model; a["inGarage"] = true; a["settings"] = SettingsJson(createPlate);
                        Req("veh_create", a, [](const Json&) { RefreshVehicles(); ReadZonesOnly(); });
                    });
                if (ui::Button("Create at player", 0.f, false, false, ready))
                    AskThen("Create vehicle", "Spawns " + model + " a few metres away from the player.", [model] {
                        Json a = ZoneArgs(); a["model"] = model; a["inGarage"] = false; a["settings"] = SettingsJson(createPlate);
                        Req("veh_create", a, [](const Json&) { RefreshVehicles(); });
                    });
                ui::Gap(6);
                ui::Caption(gCatalog.c_str(), theme::dimmer);
                ui::Caption("Nothing is written to the cloud save: the game still owns saving when you leave the garage.", theme::dimmer);
            }
            ui::EndPanel();
        }
        else if (vehSection == 3)
        {
            if (ui::BeginPanel("##vlgt", kLeft, "LIGHT STATES"))
            {
                ui::Caption("Overrides written with the car. They are live states, not garage options: packs and saved garages never store them.");
                ui::Gap(4);
                LightCombo("##lbrk", "Brake lights", &vbBrakeLights, "Off", "On");
                LightCombo("##lind", "Indicator lights (both sides)", &vbIndicators, "Off", "On");
                LightCombo("##lhbk", "Handbrake", &vbHandbrake, "Off", "On");
                LightCombo("##lful", "Full beam / high beam", &vbFullBeam, "Off", "On");
                ui::Gap(2);
                ui::Caption("Headlights");
                SetNextItemWidth(220.f);
                {
                    const char* preview = vbLights < 0 ? "Leave alone" : (vbLights == 0 ? "Normal" : vbLights == 1 ? "Forced off" : "Forced on");
                    if (BeginCombo("##lhed", preview))
                    {
                        if (Selectable("Leave alone", vbLights < 0)) vbLights = -1;
                        if (Selectable("Normal", vbLights == 0)) vbLights = 0;
                        if (Selectable("Forced off", vbLights == 1)) vbLights = 1;
                        if (Selectable("Forced on", vbLights == 2)) vbLights = 2;
                        EndCombo();
                    }
                }
                ui::Gap(6);
                ui::Caption(HaveVeh() ? ("Selected: " + gVehs[vehSel].title).c_str() : "Select a vehicle on the Garage tab.", theme::text);
                if (ui::Button("Apply to selected", 170.f, true, false, can && HaveVeh()))
                {
                    const int vid = gVehs[vehSel].id;                 // captured: the list can change while the dialog is up
                    const std::string title = gVehs[vehSel].title;
                    AskThen("Apply lights", "Writes the light states to " + title + ".", [vid] {
                        Json a = Json::Object(); a["vehicle"] = vid; a["settings"] = SettingsJson(plateBuf, true);
                        Req("veh_apply", a, [](const Json& r) {
                            Toast_(r.get("msg").str(), r.get("ok").boolean() ? theme::good : theme::bad);
                        });
                    });
                }
                SameLine(0, 8.f);
                if (ui::Button("Apply to all", 130.f, false, false, can && !gVehs.empty()))
                {
                    const std::string zsel = zoneSel;                 // captured: the garage list can change while the dialog is up
                    AskThen("Apply lights", "Writes the light states to every car in the selected garage.", [zsel] {
                        Json a = Json::Object(); a["zone"] = zsel; a["settings"] = SettingsJson(plateBuf, true);
                        Req("veh_apply_all", a, [](const Json& r) {
                            Toast_(r.get("msg").str(), r.get("ok").boolean() ? theme::good : theme::bad);
                        });
                    });
                }
                SameLine(0, 8.f);
                if (ui::Button("Reset", 90.f, false, false, true))
                    vbBrakeLights = vbIndicators = vbHandbrake = vbLights = vbFullBeam = -1;
                ui::Gap(4);
                ui::Caption("Apply also writes the rest of the editor (colours, mods, neon) exactly as it stands.", theme::dimmer);
            }
            ui::EndPanel();

            if (ui::BeginPanel("##vlgtnote", kRight, "HOW IT WORKS"))
            {
                ui::Caption("SET_VEHICLE_BRAKE_LIGHTS, SET_VEHICLE_INDICATOR_LIGHTS (left and right), SET_VEHICLE_HANDBRAKE, SET_VEHICLE_FULLBEAM and SET_VEHICLE_LIGHTS are state overrides. The game may change them again as soon as you drive, so this is for poses, screenshots and staging.");
                ui::Gap(6);
                ui::Caption("A stored car (not spawned) has no live entity, so its light states cannot be set; its colours and mods are still written into the garage entry.");
                ui::Gap(6);
                ui::Caption("Native RVAs (1.57): brake 0xB25430, indicator 0xB25320, handbrake 0xB25530, lights 0xB1E950, full beam 0xB1C950.");
            }
            ui::EndPanel();
        }
        else   // Dump
        {
            if (ui::BeginPanel("##dact", kLeft, "AUTO-DUMP SELECTED CAR"))
            {
                ui::Caption("Reads the selected vehicle and lists every value that can be edited on it, with the native function names and eboot offsets from gtadump (1.57).", theme::dimmer);
                const bool has = HaveVeh();
                ui::LabelValue("Selected", has ? ("#" + std::to_string(vehSel + 1) + "  " + gVehs[vehSel].title).c_str() : "< pick one on the Garage tab", has ? theme::accent : theme::dimmer);
                ui::Gap(2);
                if (ui::Button("AUTO-DUMP SELECTED CAR", 0.f, true, false, can && has)) DumpSelected();
                SameLine(0, 8.f);
                if (ui::Button("Read editor too", 150.f, false, false, can && has)) VehicleReadSelected();
                ui::Gap(2);
                if (!dumpText.empty())
                {
                    char lab[80]; snprintf(lab, sizeof lab, "From: %s", dumpHead.c_str());
                    ui::Caption(lab, theme::text);
                    if (ui::Button("Copy dump", 130.f, false, false, !dumpText.empty())) { SetClipboardText(dumpText.c_str()); Toast_("Dump copied", theme::good); }
                    SameLine(0, 8.f);
                    if (ui::Button("Save dump...", 130.f, false, false, !dumpText.empty()))
                    {
                        std::string f = BrowseSave("Save vehicle dump", "Text (*.txt)\0*.txt\0All files\0*.*\0", "vehdump.txt", "txt");
                        if (!f.empty())
                        {
                            FILE* fh = fopen(f.c_str(), "wb");
                            if (fh) { fwrite(dumpText.data(), 1, dumpText.size(), fh); fclose(fh); Toast_("Dump saved", theme::good); }
                            else Toast_("Could not write the file", theme::bad);
                        }
                    }
                }
                else ui::Caption("No dump yet - select a car on the Garage tab and press the button above.", theme::dimmer);
                if (dumpVehId >= 0 && !LiveVeh()) ui::Caption("Note: this is a stored car. It can be read, but writes only land on live vehicles.", theme::dimmer);
            }
            ui::EndPanel();
            if (ui::BeginPanel("##dtxt", kRight, dumpText.empty() ? "DUMP" : ("DUMP  -  " + dumpHead).c_str()))
            {
                if (BeginChild("##dumptext", ImVec2(0, 0), 0, ImGuiWindowFlags_NoBackground))
                {
                    PushFont(fonts::sm);
                    PushStyleColor(ImGuiCol_Text, theme::text);
                    TextUnformatted(dumpText.c_str());
                    PopStyleColor();
                    PopFont();
                }
                EndChild();
            }
            ui::EndPanel();
        }
    }

    // ---- Data -------------------------------------------------------------------------------------
    void PageData()
    {
        static const char* secs[] = { "Vehicles", "Weapons", "Peds", "Objects" };
        ui::Pills(secs, 4, &dataSel);
        DataSet& ds = datasets[dataSel];
        if (!ds.loaded) LoadDataset(ds);

        std::string title = std::string(ds.label) + "  -  click a row to copy its name";
        if (ui::BeginPanel("##data", kFull, title.c_str()))
        {
            if (!ds.error.empty()) ui::Caption(ds.error.c_str(), theme::bad);
            ui::Input("dsearch", nullptr, dataSearch, sizeof dataSearch, 360.f);
            SameLine(0, 12.f);
            const std::string needle = Lower(dataSearch);
            std::vector<const DataRow*> shown;
            shown.reserve(ds.rows.size());
            for (const DataRow& r : ds.rows) if (needle.empty() || r.hay.find(needle) != std::string::npos) shown.push_back(&r);
            char cnt[64]; snprintf(cnt, sizeof cnt, "%d of %d", (int)shown.size(), (int)ds.rows.size());
            ui::Caption(cnt);
            ui::Gap(2);

            ImDrawList* dl = GetWindowDrawList();
            ImGuiListClipper clip;
            clip.Begin((int)shown.size(), 32.f);
            while (clip.Step())
                for (int i = clip.DisplayStart; i < clip.DisplayEnd; i++)
                {
                    const DataRow& r = *shown[i];
                    ImRect bb; ImGuiID id;
                    std::string rid = "##d" + std::to_string(i);
                    if (!ui::Row(rid.c_str(), 28.f, bb, id)) continue;
                    bool hov, held;
                    const bool pressed = ButtonBehavior(bb, id, &hov, &held);
                    dl->AddRectFilled(bb.Min, bb.Max, ui::Col(hov ? theme::field_hi : theme::field, 0.9f), 4.f);
                    const float cy = bb.GetCenter().y - fonts::sm->FontSize * 0.5f;
                    const float w = bb.GetWidth();
                    ui::Text(dl, fonts::sm, ImVec2(bb.Min.x + 10.f, cy), ui::Col(theme::text), r.name.c_str());
                    if (!r.display.empty()) ui::Text(dl, fonts::sm, ImVec2(bb.Min.x + w * 0.30f, cy), ui::Col(theme::dim), r.display.c_str());
                    if (!r.extra.empty()) ui::Text(dl, fonts::sm, ImVec2(bb.Min.x + w * 0.55f, cy), ui::Col(theme::dimmer), r.extra.c_str());
                    if (!r.hash.empty()) { const ImVec2 ts = ui::TextSize(fonts::sm, r.hash.c_str()); ui::Text(dl, fonts::sm, ImVec2(bb.Max.x - ts.x - 10.f, cy), ui::Col(theme::accent), r.hash.c_str()); }
                    if (pressed) { SetClipboardText(r.name.c_str()); Toast_("Copied " + r.name, theme::good); }
                }
        }
        ui::EndPanel();
    }

    // ---- Tinker -----------------------------------------------------------------------------------
    void ParseTinkerCatalog(const Json& r)
    {
        tinkerCats.clear();
        for (const Json& c : r.get("categories").a) tinkerCats.push_back(c.str());

        tinkerFeats.clear();
        for (const Json& f : r.get("features").a)
        {
            TinkerFeat t;
            t.id = f.get("id").str();
            t.cat = f.get("cat").str();
            t.group = f.get("group").str();
            t.label = f.get("label").str();
            t.hint = f.get("hint").str();
            t.kind = f.get("kind").str();
            t.on = f.get("on").boolean();
            t.value = (int)f.get("value").num();
            t.min = (int)f.get("min").num();
            t.max = (int)f.get("max").num(100);
            t.text = f.get("value").str();
            for (const Json& o : f.get("options").a) t.options.push_back(o.str());
            snprintf(t.buf, sizeof t.buf, "%s", t.text.c_str());
            tinkerFeats.push_back(std::move(t));
        }

        tinkerLoaded = true;
        tinkerLoading = false;
        if (tinkerCat >= (int)tinkerCats.size()) tinkerCat = 0;
    }

    void RefreshTinker()
    {
        if (tinkerLoading) return;
        tinkerLoading = true;
        Req("tinker_catalog", Json::Object(), [](const Json& r) {
            if (!r.get("ok").boolean()) { tinkerLoading = false; Toast_("Tinker catalog unavailable", theme::bad); return; }
            ParseTinkerCatalog(r);
        });
    }

    void SendTinker(const std::string& id, const Json& value)
    {
        Json a = Json::Object();
        // "id" is reserved for the request id (CoreClient::Send stamps it), so the feature
        // goes in its own key.
        a["feature"] = id;
        a["value"] = value;
        // MPX_ stats resolve to MP0_/MP1_, so every action needs the target character.
        a["slot"] = opt.slot >= 0 ? opt.slot : 0;
        Req("tinker_action", a, [id](const Json& r) {
            for (TinkerFeat& f : tinkerFeats)
            {
                if (f.id != id) continue;
                if (f.kind == "toggle") f.on = r.get("on").boolean(f.on);
                else if (f.kind == "choice" || f.kind == "number") f.value = (int)r.get("value").num(f.value);
                else if (f.kind == "text")
                {
                    f.text = r.get("value").str(f.text.c_str());
                    snprintf(f.buf, sizeof f.buf, "%s", f.text.c_str());
                }
                break;
            }

            // Bulk text refresh (the renamer's "Load current names" returns every text field).
            const Json& texts = r.get("texts");
            if (texts.type == Json::Obj)
            {
                for (TinkerFeat& f : tinkerFeats)
                {
                    if (f.kind != "text") continue;
                    auto it = texts.o.find(f.id);
                    if (it == texts.o.end()) continue;
                    f.text = it->second.str(f.text.c_str());
                    snprintf(f.buf, sizeof f.buf, "%s", f.text.c_str());
                }
            }
        });
    }

    void TinkerHint(const TinkerFeat& f)
    {
        if (IsItemHovered() && !f.hint.empty()) { tinkerHover = f.label; tinkerHoverHint = f.hint; }
    }

    void TinkerRow(TinkerFeat& f, bool can)
    {
        if (f.kind == "toggle")
        {
            bool v = f.on;
            if (ui::Toggle(f.label.c_str(), &v)) { f.on = v; SendTinker(f.id, Json(v)); }
            TinkerHint(f);
        }
        else if (f.kind == "button")
        {
            if (ui::Button(f.label.c_str(), 0.f, false, false, can)) SendTinker(f.id, Json());
            TinkerHint(f);
        }
        else if (f.kind == "choice")
        {
            std::string cur = f.value >= 0 && f.value < (int)f.options.size() ? f.options[f.value] : "(none)";
            std::string preview = f.label + ":  " + cur;
            SetNextItemWidth(-1.f);
            if (BeginCombo(("##tinker_" + f.id).c_str(), preview.c_str()))
            {
                for (int i = 0; i < (int)f.options.size(); i++)
                {
                    std::string lab = f.options[i] + "##tinker_" + f.id + "_" + std::to_string(i);
                    if (Selectable(lab.c_str(), i == f.value))
                    {
                        f.value = i;
                        SendTinker(f.id, Json(i));
                    }
                }
                EndCombo();
            }
            TinkerHint(f);
            ui::Gap(2);
        }
        else if (f.kind == "number")
        {
            if (f.max - f.min <= 1000)
            {
                bool changed = ui::SliderInt(f.label.c_str(), &f.value, f.min, f.max);
                if (changed) f.value = (int)ImClamp(f.value, f.min, f.max);
                if (IsItemDeactivated()) SendTinker(f.id, Json(f.value));
            }
            else
            {
                PushFont(fonts::sm); PushStyleColor(ImGuiCol_Text, theme::dim);
                TextUnformatted(f.label.c_str());
                PopStyleColor(); PopFont();
                SameLine(0, 10.f);
                SetNextItemWidth(160.f);
                if (ui::InputInt(("##tinker_" + f.id).c_str(), &f.value, 160.f))
                    f.value = (int)ImClamp(f.value, f.min, f.max);
                if (IsItemDeactivatedAfterEdit()) SendTinker(f.id, Json(f.value));
            }
            TinkerHint(f);
        }
        else if (f.kind == "text")
        {
            if (ui::Input(("tinker_" + f.id).c_str(), f.label.c_str(), f.buf, sizeof f.buf, 260.f))
                f.text = f.buf;
            if (IsItemDeactivatedAfterEdit()) SendTinker(f.id, Json(f.text));
            TinkerHint(f);
        }
    }

    void PageTinker()
    {
        if (!tinkerLoaded && !tinkerLoading && core.Running()) RefreshTinker();

        if (tinkerCats.empty())
        {
            static const char* secs[] = { "Renamer", "Character", "Heists", "Unlocks", "Businesses", "Gun Van", "Tattoos", "Settings" };
            ui::Pills(secs, 8, &tinkerCat);
        }
        else
        {
            std::vector<const char*> names;
            for (const std::string& c : tinkerCats) names.push_back(c.c_str());
            ui::Pills(names.data(), (int)names.size(), &tinkerCat);
        }

        const std::string cat = tinkerCats.empty() ? std::string("Renamer") : tinkerCats[tinkerCat];
        if (ui::BeginPanel("##tinker", kFull, ("TINKER  -  " + cat).c_str()))
        {
            if (!tinkerLoaded)
            {
                ui::Caption("Reading the feature catalog from the core...", theme::warn);
                if (ui::Button("Reload catalog", 180.f)) RefreshTinker();
            }
            else
            {
                ui::Caption("Stats character (MPX_ stats are stored per character)");
                static const char* tinkerChars[] = { "Character 1", "Character 2" };
                int tinkerSlot = opt.slot >= 0 ? opt.slot : 0;
                if (ui::Segment("tinkerslot", tinkerChars, 2, &tinkerSlot)) { opt.slot = tinkerSlot; SaveSettings(); }
                ui::Gap(4);
                if (!tinkerHoverHint.empty())
                    ui::Caption((tinkerHover + "  -  " + tinkerHoverHint).c_str(), theme::dim);
                else
                    ui::Caption("Toggles apply immediately. Looped features keep running while the core is connected.");
                ui::Gap(4);

                std::vector<std::string> groups;
                for (const TinkerFeat& f : tinkerFeats)
                {
                    if (f.cat != cat) continue;
                    if (std::find(groups.begin(), groups.end(), f.group) == groups.end())
                        groups.push_back(f.group);
                }

                const float half = (GetContentRegionAvail().x - 16.f) * 0.5f;
                const int split = ((int)groups.size() + 1) / 2;
                const bool can = CanRun();

                for (int col = 0; col < 2; col++)
                {
                    const int from = col == 0 ? 0 : split;
                    const int to = col == 0 ? split : (int)groups.size();
                    if (from >= to) continue;

                    BeginChild(col == 0 ? "##tinkerL" : "##tinkerR", ImVec2(half, 0.f), 0, ImGuiWindowFlags_NoBackground);
                    for (int g = from; g < to; g++)
                    {
                        Heading(groups[g].c_str());
                        ui::Gap(3);
                        for (TinkerFeat& f : tinkerFeats)
                            if (f.cat == cat && f.group == groups[g]) TinkerRow(f, can);
                        ui::Gap(10);
                    }
                    EndChild();
                    if (col == 0) SameLine(0, 16.f);
                }
            }
        }
        ui::EndPanel();
    }

    bool TinkerNeedsTick()
    {
        static const char* ids[] = { "biz.minpayout" };
        for (const TinkerFeat& f : tinkerFeats)
        {
            if (!f.on) continue;
            for (const char* id : ids) if (f.id == id) return true;
        }
        return false;
    }

    // ---- Overlay (game UI colours) -----------------------------------------------------------------
    // Accepts #RRGGBB, RRGGBB or the 3-digit shorthand #RGB. The field itself is filtered to hex
    // digits, so this only rejects a half-typed value.
    bool HudParseHex(const char* text, int* r, int* g, int* b)
    {
        if (text == nullptr) return false;
        while (*text == ' ' || *text == '#') text++;
        const size_t n = strlen(text);
        char digits[8];
        if (n == 3)
        {
            digits[0] = digits[1] = text[0];
            digits[2] = digits[3] = text[1];
            digits[4] = digits[5] = text[2];
            digits[6] = '\0';
        }
        else if (n == 6)
        {
            memcpy(digits, text, 6);
            digits[6] = '\0';
        }
        else
            return false;

        for (int i = 0; i < 6; i++)
        {
            const char c = digits[i];
            const bool hex = (c >= '0' && c <= '9') || (c >= 'a' && c <= 'f') || (c >= 'A' && c <= 'F');
            if (!hex) return false;
        }

        const unsigned long v = strtoul(digits, nullptr, 16);
        *r = (int)((v >> 16) & 0xFF);
        *g = (int)((v >> 8) & 0xFF);
        *b = (int)(v & 0xFF);
        return true;
    }

    void HudSyncFromHex()
    {
        hudHexOk = HudParseHex(hudHexBuf, &hudR, &hudG, &hudB);
    }

    std::string HudHex(int r, int g, int b)
    {
        char buf[16];
        snprintf(buf, sizeof buf, "#%02X%02X%02X", r, g, b);
        return buf;
    }

    void ReadHudPalette()
    {
        hudNote = "Reading the HUD palette...";
        Req("overlay_colours", Json::Object(), [](const Json& r) {
            if (!r.get("ok").boolean())
            {
                hudNote = r.get("msg").str("Could not read the HUD palette.");
                return;
            }

            hudRows.clear();
            for (const Json& s : r.get("slots").a)
            {
                HudRow row;
                row.index = (int)s.get("index").num();
                row.name = s.get("name").str();
                row.r = (int)s.get("r").num();
                row.g = (int)s.get("g").num();
                row.b = (int)s.get("b").num();
                row.a = (int)s.get("a").num();
                hudRows.push_back(std::move(row));
            }
            hudLoaded = !hudRows.empty();
            hudNote = r.get("msg").str();
        });
    }

    void ApplyHudColour()
    {
        HudSyncFromHex();
        if (!hudHexOk)
        {
            hudNote = "That is not a hex colour. Type 6 digits (RRGGBB), for example FFFFFF.";
            return;
        }

        Json a = Json::Object();
        a["r"] = hudR;
        a["g"] = hudG;
        a["b"] = hudB;
        a["a"] = 255;
        Req("overlay_apply", a, [](const Json& r) {
            hudNote = r.get("msg").str();
            if (r.get("ok").boolean()) ReadHudPalette();
        });
    }

    const char* const kHudPresetHex[8] = { "FFFFFF", "82DCFF", "3CF0C8", "FADC3C", "FF9632", "FF69B4", "A868FF", "FF505A" };

    bool HudPresets()
    {
        static const ImU32 sw[] = {
            IM_COL32(255, 255, 255, 255), IM_COL32(130, 220, 255, 255), IM_COL32(60, 240, 200, 255),
            IM_COL32(250, 220, 60, 255), IM_COL32(255, 150, 50, 255), IM_COL32(255, 105, 180, 255),
            IM_COL32(168, 104, 255, 255), IM_COL32(255, 80, 90, 255),
        };
        bool changed = false;
        ImGuiWindow* w = GetCurrentWindow();
        const float width = GetContentRegionAvail().x - 8.f;
        const float cell = (width - 7.f * 6.f) / 8.f;
        const ImVec2 sp = GetCursorScreenPos();
        ImDrawList* dl = GetWindowDrawList();
        for (int i = 0; i < 8; i++)
        {
            const ImRect rr(sp + ImVec2(i * (cell + 6.f), 0.f), sp + ImVec2(i * (cell + 6.f) + cell, 30.f));
            const ImGuiID sid = w->GetID(i + 700);
            bool hov, held;
            if (ItemAdd(rr, sid) && ButtonBehavior(rr, sid, &hov, &held))
            {
                SetBuf(hudHexBuf, sizeof hudHexBuf, kHudPresetHex[i]);
                changed = true;
            }
            dl->AddRectFilled(rr.Min, rr.Max, sw[i], 5.f);
            // Ring on the swatch that matches the field, so the picked preset stays visible.
            if (strcmp(hudHexBuf, kHudPresetHex[i]) == 0)
                dl->AddRect(rr.Min - ImVec2(2, 2), rr.Max + ImVec2(2, 2), ui::Col(theme::accent), 7.f, 0, 2.f);
            if (hov) dl->AddRect(rr.Min - ImVec2(1, 1), rr.Max + ImVec2(1, 1), ui::Col(theme::text, 0.8f), 6.f, 0, 1.5f);
        }
        ui::Gap(34.f);
        return changed;
    }

    // A small mock of the online front end so the picked colour is visible before it is applied.
    void HudPreview(int r, int g, int b)
    {
        ImGuiWindow* w = GetCurrentWindow();
        const ImVec2 p = w->DC.CursorPos;
        const float width = GetContentRegionAvail().x - 8.f;
        const float h = 132.f;
        ItemSize(ImVec2(width, h + 4.f), 0.f);
        ImDrawList* dl = GetWindowDrawList();
        const ImVec4 c((float)r / 255.f, (float)g / 255.f, (float)b / 255.f, 1.f);
        const ImRect bb(p, p + ImVec2(width, h));
        dl->AddRectFilled(bb.Min, bb.Max, ui::Col(ImVec4(0.05f, 0.06f, 0.09f, 1.f)), 6.f);
        dl->AddRect(bb.Min, bb.Max, ui::Col(theme::border, 0.7f), 6.f);

        const char* tabs[] = { "PLAYER LIST", "STATS", "OPTIONS" };
        float x = bb.Min.x + 10.f;
        for (int i = 0; i < 3; i++)
        {
            const float tw = i == 0 ? 104.f : 72.f;
            const ImRect tab(ImVec2(x, bb.Min.y + 10.f), ImVec2(x + tw, bb.Min.y + 34.f));
            dl->AddRectFilled(tab.Min, tab.Max, ui::Col(i == 0 ? c : ui::Mix(theme::field, theme::panel, 0.35f)), 4.f);
            if (i == 0) dl->AddRect(tab.Min, tab.Max, ui::Col(ui::Mix(c, ImVec4(1, 1, 1, 1), 0.35f)), 4.f);
            const ImVec2 ts = ui::TextSize(fonts::sm, tabs[i]);
            ui::Text(dl, fonts::sm, ImVec2(tab.GetCenter().x - ts.x * 0.5f, tab.GetCenter().y - fonts::sm->FontSize * 0.5f),
                     ui::Col(i == 0 ? ui::Mix(c, ImVec4(0, 0, 0, 1), 0.65f) : theme::dim), tabs[i]);
            x += tw + 6.f;
        }

        for (int i = 0; i < 3; i++)
        {
            const ImRect row(ImVec2(bb.Min.x + 10.f, bb.Min.y + 42.f + i * 24.f), ImVec2(bb.Max.x - 10.f, bb.Min.y + 60.f + i * 24.f));
            dl->AddRectFilled(row.Min, row.Max, ui::Col(i == 0 ? ui::Mix(theme::panel, c, 0.30f) : theme::field, 0.9f), 3.f);
            dl->AddRectFilled(ImVec2(row.Min.x, row.Min.y), ImVec2(row.Min.x + 3.f, row.Max.y), ui::Col(c), 2.f);
            dl->AddRectFilled(ImVec2(row.Min.x + 12.f, row.Min.y + 5.f), ImVec2(row.Min.x + 82.f, row.Min.y + 10.f),
                              ui::Col(theme::dim, i == 0 ? 0.85f : 0.45f), 2.f);
            dl->AddRectFilled(ImVec2(row.Max.x - 60.f, row.Min.y + 5.f), ImVec2(row.Max.x - 10.f, row.Min.y + 10.f),
                              ui::Col(i == 0 ? c : theme::dimmer, 0.8f), 2.f);
        }

        const ImRect bar(ImVec2(bb.Min.x + 10.f, bb.Min.y + h - 18.f), ImVec2(bb.Max.x - 10.f, bb.Min.y + h - 8.f));
        dl->AddRectFilled(bar.Min, bar.Max, ui::Col(theme::off), 3.f);
        dl->AddRectFilled(bar.Min, ImVec2(bar.Min.x + bar.GetWidth() * 0.62f, bar.Max.y), ui::Col(c), 3.f);
    }

    // ---- Banner exporter (interaction menu texture) -------------------------------------------------
#ifndef ARISE_RELEASE
    void BannerReleasePreview()
    {
        if (bannerSrv) { bannerSrv->Release(); bannerSrv = nullptr; }
        if (bannerTex) { bannerTex->Release(); bannerTex = nullptr; }
    }

    // The menu header file is always 512x512 DXT5; the game-texture mode uses the chosen size.
    int BannerOutWidth() { return bannerOut == 1 ? 512 : bannerW; }
    int BannerOutHeight() { return bannerOut == 1 ? 512 : bannerH; }

    void BannerBuildPreview()
    {
        BannerReleasePreview();
        if (!bannerPixels.ok())
            return;

        ID3D11Device* device = (ID3D11Device*)app::D3DDevice();
        if (device == nullptr)
            return;

        // The preview is the composed texture, not the raw image, so the size and fit can be judged.
        std::vector<unsigned char> image;
        if (!bannerpack::Compose(bannerPixels, BannerOutWidth(), BannerOutHeight(), bannerFit, image))
            return;

        D3D11_TEXTURE2D_DESC desc = {};
        desc.Width = (UINT)BannerOutWidth();
        desc.Height = (UINT)BannerOutHeight();
        desc.MipLevels = 1;
        desc.ArraySize = 1;
        desc.Format = DXGI_FORMAT_B8G8R8A8_UNORM;
        desc.SampleDesc.Count = 1;
        desc.Usage = D3D11_USAGE_IMMUTABLE;
        desc.BindFlags = D3D11_BIND_SHADER_RESOURCE;

        D3D11_SUBRESOURCE_DATA data = {};
        data.pSysMem = image.data();
        data.SysMemPitch = (UINT)BannerOutWidth() * 4;
        if (FAILED(device->CreateTexture2D(&desc, &data, &bannerTex)))
            return;

        D3D11_SHADER_RESOURCE_VIEW_DESC view = {};
        view.Format = desc.Format;
        view.ViewDimension = D3D11_SRV_DIMENSION_TEXTURE2D;
        view.Texture2D.MipLevels = 1;
        if (FAILED(device->CreateShaderResourceView(bannerTex, &view, &bannerSrv)))
            BannerReleasePreview();
    }

    void BannerLoad(int frame)
    {
        if (bannerPath.empty())
        {
            bannerNote = "Choose an image first.";
            return;
        }

        bannerNote = "Reading the image...";
        std::string error;
        bannerpack::Image loaded;
        if (!bannerpack::Load(bannerPath, frame, loaded, error))
        {
            bannerPixels = bannerpack::Image();
            BannerReleasePreview();
            bannerNote = error;
            return;
        }

        bannerPixels = std::move(loaded);
        bannerFrame = std::clamp(frame, 0, bannerPixels.frames - 1);
        BannerBuildPreview();

        char note[160];
        snprintf(note, sizeof note, "Loaded %dx%d, %d frame%s. Pick the texture size and export.",
                 bannerPixels.width, bannerPixels.height, bannerPixels.frames, bannerPixels.frames == 1 ? "" : "s");
        bannerNote = note;
    }

    void BannerExport()
    {
        if (!bannerPixels.ok())
        {
            bannerNote = "Load an image first.";
            return;
        }
        const int outW = BannerOutWidth();
        const int outH = BannerOutHeight();
        if (outW < 4 || outW > 4096 || outH < 4 || outH > 4096)
        {
            bannerNote = "The texture size must be between 4 and 4096 pixels each way.";
            return;
        }

        std::vector<unsigned char> image;
        if (!bannerpack::Compose(bannerPixels, outW, outH, bannerFit, image))
        {
            bannerNote = "The image could not be resized to that size.";
            return;
        }

        const std::string dir = FcHome() + "\\banner";
        CreateDirectoryA(dir.c_str(), nullptr);

        std::string error;
        if (bannerOut == 1)
        {
            // Menu header file: same layout as the original background.dds the menu ships with.
            if (!bannerpack::WriteDdsDxt5(dir + "\\background.dds", outW, outH, image, error))
            {
                bannerNote = "DDS: " + error;
                return;
            }
            const bool pngOk = bannerpack::WritePng(dir + "\\background.png", outW, outH, image, error);
            const std::string notes = bannerpack::MenuHeaderNotes(bannerPath, bannerFrame, bannerPixels.frames, bannerFit);
            FILE* f = fopen((dir + "\\install.txt").c_str(), "wb");
            if (f)
            {
                fwrite(notes.data(), 1, notes.size(), f);
                fclose(f);
            }
            bannerNote = "Exported background.dds (512x512 DXT5) to " + dir +
                         (pngOk ? "." : " (the PNG check image failed).");
            Toast_("Menu header file exported", theme::good);
            SaveSettings();
            return;
        }

        if (!bannerpack::WriteDds(dir + "\\interaction_bgd.dds", outW, outH, image, error))
        {
            bannerNote = "DDS: " + error;
            return;
        }
        const bool pngOk = bannerpack::WritePng(dir + "\\interaction_bgd.png", outW, outH, image, error);

        std::string notes = bannerpack::InstallNotes(bannerPath, bannerFrame, bannerPixels.frames, outW, outH, bannerFit);
        FILE* f = fopen((dir + "\\install.txt").c_str(), "wb");
        if (f)
        {
            fwrite(notes.data(), 1, notes.size(), f);
            fclose(f);
        }

        bannerNote = "Exported interaction_bgd.dds to " + dir + (pngOk ? "." : " (the PNG check image failed).");
        Toast_("Banner texture exported", theme::good);
        SaveSettings();
    }

    // ---- writing the header texture inside the running game -------------------------------------

    void BannerLocate()
    {
        bannerMemNote = "Looking for the header texture in the game memory...";
        Json a = Json::Object();
        a["scan"] = true;                 // use the pin when it is good, scan when it went stale
        Req("banner_scan", a, [](const Json& r) {
            bannerMemFound = r.get("ok").boolean();
            bannerMemNote = r.get("msg").str(bannerMemFound ? "Header texture located." : "Header texture not found.");
        });
    }

#endif   // !ARISE_RELEASE

    // ---- waiting for the header sprite ----------------------------------------------------------
    // The interaction menu's sprite (interaction_bgd) is only in memory while the menu is drawn,
    // and it moves every session. An apply that lands too early therefore fails; instead of asking
    // the user to retry, the tool re-checks every few seconds and writes the prepared file as soon
    // as the sprite appears.
    struct BannerWatchState
    {
        bool active = false;
        double next = 0.0;
        double until = 0.0;
        std::string path;
        int tries = 0;
    };
    BannerWatchState bannerWatch;

    void BannerWatchBegin(const std::string& path)
    {
        bannerWatch.active = true;
        bannerWatch.path = path;
        bannerWatch.tries = 0;
        bannerWatch.next = ImGui::GetTime() + 4.0;
        bannerWatch.until = ImGui::GetTime() + 5.0 * 60.0;
    }

    void BannerWatchTick()
    {
        if (!bannerWatch.active) return;

        const double now = ImGui::GetTime();
        if (now > bannerWatch.until)
        {
            bannerWatch.active = false;
            bannerMemNote = "The interaction menu header never appeared. Open the interaction menu, then press APPLY TO HEADER.";
            return;
        }

        if (now < bannerWatch.next) return;

        // A locate asks the console to read the whole game's memory, which takes several seconds.
        // The core runs one command at a time, so while that happens every button in the tool is
        // disabled. Wait for an idle moment instead of freezing the window every few seconds: the
        // checks back off and never interrupt an action the user just started.
        if (st.busy || !pending.empty() || !st.game)
        {
            bannerWatch.next = now + 2.0;
            return;
        }

        const double gap = std::min(45.0, 15.0 + 5.0 * bannerWatch.tries);
        bannerWatch.next = now + gap;
        bannerWatch.tries++;
        bannerMemNote = "Waiting for the interaction menu header (check " + std::to_string(bannerWatch.tries) + ")...";

        Json scan = Json::Object();
        scan["scan"] = true;              // uses a good pin instantly, scans when it went stale
        scan["quick"] = true;             // background retry: on-console scan only, never the page walk
        Req("banner_scan", scan, [](const Json& r) {
            if (!bannerWatch.active) return;
            if (!r.get("ok").boolean()) return;          // still not drawn: keep waiting

            Json a = Json::Object();
            a["path"] = bannerWatch.path;
            a["layout"] = bannerLayout;
            Req("banner_apply", a, [](const Json& w) {
                bannerWatch.active = false;
                bannerMemFound = w.get("ok").boolean();
                bannerMemNote = w.get("msg").str();
                Toast_(bannerMemNote, bannerMemFound ? theme::good : theme::bad);
            });
        });
    }

    // Writes one picture into the live header: compose at the sprite size, BC1 in the console block
    // order, then ask the core to patch the texture. <paramref name="waitForMenu"/> starts the
    // background retry when the sprite is not drawn yet; the automatic apply on connect leaves it
    // off so a game that is simply sitting in the menu never gets scanned in the background.
    void BannerApplyImage(const bannerpack::Image& source, int fit, bool waitForMenu = true)
    {
        std::vector<unsigned char> image;
        if (!bannerpack::Compose(source, 512, 128, fit, image))
        {
            bannerMemNote = "The image could not be resized to 512 x 128.";
            return;
        }

        const std::string dir = FcHome() + "\\banner";
        CreateDirectoryA(dir.c_str(), nullptr);
        const std::string raw = dir + "\\header_patch.bin";
        std::string error;
        if (!bannerpack::WriteRawBc1(raw, 512, 128, image, bannerLayout, error))
        {
            bannerMemNote = "Patch: " + error;
            return;
        }

        bannerMemNote = "Writing the header texture...";
        Json a = Json::Object();
        a["path"] = raw;
        a["layout"] = bannerLayout;
        Req("banner_apply", a, [raw, waitForMenu](const Json& r) {
            bannerMemFound = r.get("ok").boolean() || bannerMemFound;
            bannerMemNote = r.get("msg").str();
            // The sprite only exists while the interaction menu is on screen, and its address moves
            // with every game session. Rather than fail, keep checking for it in the background and
            // write the picture the moment it appears.
            if (!r.get("ok").boolean() && waitForMenu)
                BannerWatchBegin(raw);
        });
    }

    void BannerApplyMemory()
    {
        if (!bannerPixels.ok())
        {
            bannerMemNote = "Load an image first.";
            return;
        }
        BannerApplyImage(bannerPixels, bannerFit);
    }

    void BannerRestoreMemory()
    {
        bannerMemNote = "Putting the original header back...";
        Req("banner_restore", Json::Object(), [](const Json& r) {
            bannerMemNote = r.get("msg").str();
        });
    }

#ifndef ARISE_RELEASE
    void PageOverlayBanner()
    {
        if (ui::BeginPanel("##bnrsrc", kLeft, "BANNER IMAGE"))
        {
            ui::Caption("Turns an image (PNG, JPG, a GIF frame or an existing DDS) into the picture the interaction menu header shows. GAME HEADER (MEMORY) writes it straight into the running game; the exports below write files for a game-file install instead.");
            ui::Gap(6);

            if (ui::Button("CHOOSE IMAGE", 150.f, true, false, true))
            {
                const std::string picked = BrowseFile("Choose a banner image",
                    "Images (*.png;*.jpg;*.jpeg;*.gif;*.bmp;*.dds)\0*.png;*.jpg;*.jpeg;*.gif;*.bmp;*.dds\0Textures (*.dds)\0*.dds\0All files (*.*)\0*.*\0");
                if (!picked.empty())
                {
                    bannerPath = picked;
                    bannerFrame = 0;
                    BannerLoad(0);
                    SaveSettings();
                }
            }
            ImGui::SameLine(0, 8.f);
            if (ui::Button("OPEN FOLDER", 120.f, false, false, true))
            {
                const std::string dir = FcHome() + "\\banner";
                CreateDirectoryA(dir.c_str(), nullptr);
                ShellExecuteA(nullptr, "open", dir.c_str(), nullptr, nullptr, SW_SHOWNORMAL);
            }

            ui::Gap(4);
            ui::Caption(bannerPath.empty() ? "No image selected." : bannerPath.c_str(), theme::dim);

            if (bannerPixels.ok())
            {
                ui::Gap(6);
                if (bannerPixels.frames > 1)
                {
                    if (ui::SliderInt("GIF frame", &bannerFrame, 0, bannerPixels.frames - 1))
                        BannerLoad(bannerFrame);
                    ui::Caption("A texture is one frame, so pick the frame to use. GTA cannot animate a texture.", theme::dimmer);
                    ui::Gap(4);
                }

                static const char* outs[] = { "Menu header file", "Game texture (OpenIV)" };
                ui::Caption("Output");
                if (ui::Segment("bnrout", outs, 2, &bannerOut))
                    BannerBuildPreview();
                ui::Gap(4);
                if (bannerOut == 1)
                {
                    ui::Caption("Size is fixed at 512 x 512 DXT5, the layout of the menu's own header file (background.dds).");
                }
                else
                {
                    ui::Caption("Texture size (the size the sprite uses)");
                    ui::InputNumber("##bnrw", 86.f, false, &bannerW, nullptr);
                    ImGui::SameLine(0, 6.f);
                    ui::Caption("x");
                    ImGui::SameLine(0, 6.f);
                    ui::InputNumber("##bnrh", 86.f, false, &bannerH, nullptr);
                    bannerW = std::clamp(bannerW, 4, 4096);
                    bannerH = std::clamp(bannerH, 4, 4096);
                    ImGui::SameLine(0, 10.f);
                    if (ui::SmallButton("512x128", 84.f)) { bannerW = 512; bannerH = 128; }
                    ImGui::SameLine(0, 6.f);
                    if (ui::SmallButton("1024x256", 90.f)) { bannerW = 1024; bannerH = 256; }
                }
                ui::Gap(6);

                static const char* fits[] = { "Stretch", "Cover", "Contain" };
                ui::Segment("bnrfit", fits, 3, &bannerFit);
                ui::Gap(6);
                if (ui::Button(bannerOut == 1 ? "EXPORT background.dds + NOTES" : "EXPORT DDS + NOTES", 0.f, true, false, true))
                    BannerExport();
                ui::Gap(4);
                ui::Caption(bannerNote.c_str(), theme::dim);
            }
            else
            {
                ui::Gap(6);
                ui::Caption(bannerNote.c_str(), theme::warn);
            }

            ui::Gap(10);
            ui::Caption("GAME HEADER (MEMORY)", theme::text);
            ui::Caption("Writes the header sprite inside the running game. Nothing is installed on the console, and RESTORE puts the bytes back that were there before the first apply.", theme::dimmer);
            ui::Gap(4);
            ui::Caption("Pixel order the build uses");
            if (ImGui::BeginCombo("##bnrlay", bannerpack::BannerLayoutName(bannerLayout)))
            {
                for (int i = 0; i < bannerpack::BannerLayoutCount(); i++)
                {
                    if (ImGui::Selectable(bannerpack::BannerLayoutName(i), i == bannerLayout))
                    {
                        bannerLayout = i;
                        SaveSettings();
                    }
                }
                ImGui::EndCombo();
            }
            ui::Caption(bannerpack::BannerLayoutHint(bannerLayout), theme::dimmer);
            ui::Gap(4);
            const bool live = CanRun();
            if (ui::Button("LOCATE HEADER", 150.f, false, false, live))
                BannerLocate();
            ImGui::SameLine(0, 8.f);
            if (ui::Button("APPLY TO HEADER", 0.f, true, false, live && bannerPixels.ok()))
                BannerApplyMemory();
            if (ui::Button("RESTORE ORIGINAL HEADER", 0.f, false, false, live))
                BannerRestoreMemory();
            ui::Gap(2);
            ui::Caption(bannerMemNote.c_str(), theme::dim);
        }
        ui::EndPanel();

        if (ui::BeginPanel("##bnrprev", kRight, "PREVIEW"))
        {
            // Rebuild when the size, fit or output changed, so the preview is always the exported file.
            static int shownW = -1, shownH = -1, shownFit = -1, shownOut = -1;
            if (bannerPixels.ok() && (!bannerSrv || bannerW != shownW || bannerH != shownH || bannerFit != shownFit ||
                                      bannerOut != shownOut))
            {
                BannerBuildPreview();
                shownW = bannerW;
                shownH = bannerH;
                shownFit = bannerFit;
                shownOut = bannerOut;
            }

            if (bannerSrv)
            {
                const float w = ImGui::GetContentRegionAvail().x - 8.f;
                const float ratio = (float)BannerOutHeight() / (float)BannerOutWidth();
                ImGui::Image((ImTextureID)bannerSrv, ImVec2(w, std::min(w * ratio, 190.f)));
                char size[80];
                snprintf(size, sizeof size, "%d x %d  -  %s", BannerOutWidth(), BannerOutHeight(), bannerpack::FitName(bannerFit));
                ui::Gap(4);
                ui::Caption(size, theme::dim);
            }
            else
                ui::Caption("No preview yet.");

            ui::Gap(6);
            if (bannerOut == 1)
            {
                ui::Caption("What gets replaced", theme::text);
                ui::Caption("The menu's own header picture: header\\background.dds in the menu folder next to the payload (the file is 512 x 512 DXT5, 262,272 bytes).");
                ui::Gap(4);
                ui::Caption("Install: back up the current background.dds, drop this one in with the same name, then restart the menu (or the game). No RPF, YTD or commonmenu.ytd edit is involved.");
                ui::Gap(4);
                ui::Caption("The header is a wide strip, so a square texture is stretched into it. If the picture looks flattened in game, pre-squash the artwork to the strip shape before exporting.");
                ui::Gap(4);
                ui::Caption("Exported to %LOCALAPPDATA%\\FC\\banner: background.dds, a PNG check image and install.txt.", theme::dim);
            }
            else
            {
                ui::Caption("What gets replaced", theme::text);
                ui::Caption("commonmenu.ytd -> interaction_bgd, the banner sprite the interaction menu draws above the option list.");
                ui::Gap(4);
                ui::Caption("The moving shine stays: that is mp_menu_glare, a Scaleform Flash movie, not a texture. Animation would have to be a GFX/BIK replacement, which this exporter does not build.");
                ui::Gap(4);
                ui::Caption("Install is a game-file mod (OpenIV on PC, an asset mod on the PS5). The exporter writes interaction_bgd.dds, a PNG check image and install.txt to %LOCALAPPDATA%\\FC\\banner; it cannot write the RPF itself.");
                ui::Gap(4);
                ui::Caption("GAME HEADER (MEMORY) on the left skips files entirely: it finds this sprite in the running game and rewrites its pixels, and RESTORE puts the original bytes back.");
                ui::Gap(4);
                ui::Caption("512x128 is the usual 4:1 banner. If the original sprite uses another size, export at that size so its layout stays correct.", theme::dim);
            }
        }
        ui::EndPanel();
    }
#endif   // !ARISE_RELEASE

    void PageOverlay()
    {
#ifndef ARISE_RELEASE
        if (opt.banner)
        {
            static const char* tabs[] = { "Colour", "Banner image" };
            ui::Pills(tabs, 2, &hudTab);
            if (hudTab == 1)
            {
                PageOverlayBanner();
                return;
            }
        }
#endif

        HudSyncFromHex();

        if (ui::BeginPanel("##hudctl", kLeft, "GAME UI COLOUR"))
        {
            ui::Caption("Recolours the blue used by the online pause menu, player list, progress bars and header tabs. The game's HUD palette is addressed by entry number, so nothing is found by scanning the screen.");
            ui::Gap(2);
            ui::Caption("The same entries also tint blips, the weapon wheel and some HUD highlights, so those change with it. RESTORE puts the exact read values back.", theme::dimmer);
            ui::Gap(6);
            if (HudPresets())
            {
                HudSyncFromHex();
                hudNote = "Preset picked - press APPLY TO GAME UI.";
            }
            ui::Gap(4);
            const bool hexEdited = ui::Input("##hudhex", "Hex colour (RRGGBB)", hudHexBuf, (int)sizeof hudHexBuf, 168.f,
                                             ImGuiInputTextFlags_CharsHexadecimal | ImGuiInputTextFlags_CharsUppercase);
            if (hexEdited)
            {
                HudSyncFromHex();
                hudNote = hudHexOk
                    ? std::string("Colour #") + HudHex(hudR, hudG, hudB) + " ready - press APPLY TO GAME UI."
                    : "Keep typing: 6 hex digits, for example FFFFFF.";
            }
            if (IsItemDeactivatedAfterEdit())
                SaveSettings();   // the field is the saved colour, so store it when editing ends
            ui::Gap(4);
            HudPreview(hudHexOk ? hudR : 120, hudHexOk ? hudG : 120, hudHexOk ? hudB : 120);
            ui::Gap(2);
            ui::Caption(hudHexOk ? (std::string("Selected #") + HudHex(hudR, hudG, hudB)).c_str() : "Waiting for a valid hex colour",
                        hudHexOk ? theme::text : theme::warn);
            ui::Gap(6);

            const bool can = CanRun();
            if (ui::Button("APPLY TO GAME UI", 0.f, true, false, can && hudHexOk))
            {
                const std::string hex = HudHex(hudR, hudG, hudB);
                AskThen("Game UI colour", "Replace the HUD palette entries the online interface draws with #" + hex + "?", [] { ApplyHudColour(); });
            }
            if (ui::Button("RESTORE READ COLOUR", 0.f, false, false, can && hudLoaded))
                AskThen("Restore UI colour", "Put back the palette values read from the game before the last apply?", [] {
                    Req("overlay_restore", Json::Object(), [](const Json& r) {
                        hudNote = r.get("msg").str();
                        if (r.get("ok").boolean()) ReadHudPalette();
                    });
                });
            if (ui::Button("READ PALETTE", 150.f, false, false, can)) ReadHudPalette();
            SameLine(0, 8.f);
            if (ui::Button("USE WHITE", 120.f, false, false, true))
            {
                SetBuf(hudHexBuf, sizeof hudHexBuf, "FFFFFF");
                HudSyncFromHex();
                hudNote = "White picked - press APPLY TO GAME UI.";
            }
            ui::Gap(6);
            if (ui::Toggle("Apply automatically when GTA connects", &hudAuto))
            {
                SaveSettings();
                if (!hudAuto)
                    hudNote = "Automatic apply is off.";
                else if (CanRun() && hudHexOk)
                {
                    hudNote = "Automatic apply is on - applying the colour now.";
                    ApplyHudColour();
                }
                else
                    hudNote = "The colour will be applied on the next connection.";
            }
            ui::Gap(4);
            ui::Caption(hudNote.c_str(), hudHexOk && hudLoaded ? theme::dim : theme::warn);
        }
        ui::EndPanel();

        if (ui::BeginPanel("##hudlist", kRight, "HUD PALETTE ENTRIES"))
        {
            if (!hudLoaded)
            {
                ui::Caption("Press READ PALETTE to show the live values. Applying the colour also reads them first, so RESTORE always has the exact colours that were there before.");
            }
            else
            {
                ImDrawList* dl = GetWindowDrawList();
                for (const HudRow& row : hudRows)
                {
                    ImRect bb; ImGuiID id;
                    const std::string key = "##hud" + std::to_string(row.index);
                    if (!ui::Row(key.c_str(), 27.f, bb, id)) continue;
                    dl->AddRectFilled(bb.Min, bb.Max, ui::Col(theme::field, 0.6f), 4.f);
                    dl->AddRectFilled(bb.Min + ImVec2(8, 7), bb.Min + ImVec2(32, 21),
                                      ui::Col(ImVec4(row.r / 255.f, row.g / 255.f, row.b / 255.f, 1.f)), 3.f);
                    dl->AddRect(bb.Min + ImVec2(8, 7), bb.Min + ImVec2(32, 21), ui::Col(theme::border), 3.f);
                    const float cy = bb.GetCenter().y - fonts::sm->FontSize * 0.5f;
                    char idx[24];
                    snprintf(idx, sizeof idx, "%d", row.index);
                    ui::Text(dl, fonts::sm, ImVec2(bb.Min.x + 42.f, cy), ui::Col(theme::dimmer), idx);
                    ui::Text(dl, fonts::sm, ImVec2(bb.Min.x + 82.f, cy), ui::Col(theme::text), row.name.c_str());
                    const std::string hex = HudHex(row.r, row.g, row.b);
                    const ImVec2 ts = ui::TextSize(fonts::sm, hex.c_str());
                    ui::Text(dl, fonts::sm, ImVec2(bb.Max.x - ts.x - 10.f, cy), ui::Col(theme::dim), hex.c_str());
                }
                ui::Gap(8);
                ui::Caption("These are palette entries, read with GET_HUD_COLOUR and written with REPLACE_HUD_COLOUR_WITH_RGBA. The bars follow the entry the front end asks for, so a display filter on your monitor or capture card cannot change the result.");
            }
        }
        ui::EndPanel();
    }

    // ---- Settings ---------------------------------------------------------------------------------
    void PageSettings()
    {
        static int sec = 0;
        static const char* secs[] = { "Theme", "Interface", "About" };
        ui::Pills(secs, 3, &sec);

        if (sec == 0)
        {
            if (ui::BeginPanel("##th_a", kA, "PRESETS"))
            {
                for (int i = 0; i < theme::kPresetCount; i++)
                {
                    const theme::Preset& p = theme::kPresets[i];
                    char lab[48]; snprintf(lab, sizeof lab, "%s###pre%d", p.name, i);
                    ImRect bb; ImGuiID id;
                    if (!ui::Row(lab, 30.f, bb, id)) continue;
                    bool hov, held;
                    if (ButtonBehavior(bb, id, &hov, &held)) { presetIdx = i; theme::Apply(i, false); ui::ApplyStyle(); SaveSettings(); }
                    ImDrawList* dl = GetWindowDrawList();
                    dl->AddRectFilled(bb.Min, bb.Max, ui::Col(hov ? theme::field_hi : theme::field), 5.f);
                    if (presetIdx == i) dl->AddRect(bb.Min, bb.Max, ui::Col(theme::accent, 0.8f), 5.f);
                    dl->AddRectFilled(bb.Min + ImVec2(8, 7), bb.Min + ImVec2(24, 23), ui::Col(p.accent), 4.f);
                    dl->AddRectFilled(bb.Min + ImVec2(28, 7), bb.Min + ImVec2(44, 23), ui::Col(p.panel), 4.f);
                    dl->AddRect(bb.Min + ImVec2(28, 7), bb.Min + ImVec2(44, 23), ui::Col(p.border), 4.f);
                    ui::Text(dl, fonts::sm, bb.Min + ImVec2(56, 8), ui::Col(theme::text), p.name);
                }
            }
            ui::EndPanel();
            if (ui::BeginPanel("##th_b", kRight, "ACCENT"))
            {
                ui::Caption("Pick a hue or a swatch");
                if (ui::AccentPicker(&theme::accent)) { ui::ApplyStyle(); }
                if (IsMouseReleased(0)) SaveSettings();
                if (ui::Button("Reset accent", 0.f)) { theme::accent = theme::kPresets[presetIdx].accent; ui::ApplyStyle(); SaveSettings(); }
            }
            ui::EndPanel();
            if (ui::BeginPanel("##th_c", kB, "BACKGROUND"))
            {
                static const char* fx[] = { "None", "Stars", "Embers", "Rain" };
                bool c = ui::Segment("fx", fx, 4, &fxMode);
                ui::Gap(4);
                c |= ui::SliderInt("Density", &fxDensity, 5, 100);
                c |= ui::Toggle("Accent glow on the header", &glow);
                if (c) SaveSettings();
            }
            ui::EndPanel();
        }
        else if (sec == 1)
        {
            if (ui::BeginPanel("##if_a", kA, "INTERFACE"))
            {
                bool c = ui::Toggle("Animations", &ui::animations);
                int op = (int)(ui::bg_opacity * 100.f);
                if (ui::SliderInt("Card opacity", &op, 40, 100)) { ui::bg_opacity = op / 100.f; c = true; }
                if (ui::SliderInt("Corner rounding", &roundingPct, 0, 16)) { ui::rounding = (float)roundingPct; c = true; }
                c |= ui::Toggle("Show activity log in Session", &opt.showLog);
#ifndef ARISE_RELEASE
                c |= ui::Toggle("Header banner", &opt.banner);
#endif
                if (c) SaveSettings();
#ifndef ARISE_RELEASE
                ui::Caption("Header picture download/apply is off by default; turn it on to use the banner.", theme::dimmer);
#endif
            }
            ui::EndPanel();
            if (ui::BeginPanel("##if_b", kB, "SETTINGS FILE"))
            {
                ui::Caption(SettingsPath().c_str());
                if (ui::Button("Save now", 0.f)) { SaveSettings(); Toast_("Settings saved", theme::good); }
            }
            ui::EndPanel();
        }
        else
        {
            if (ui::BeginPanel("##ab_a", kA, "FC"))
            {
                Heading("GTA V Online 1.57 on PS5, run from your PC");
                ui::Caption("Outfit editor, property unlocker, fast run, custom K/D, stat tools, session roster and data browser.");
                ui::Gap(4);
                ui::Caption("The menu is a Dear ImGui (DX11) front end in the targetgui style. All console work runs in a worker bundled inside this exe.");
                ui::Gap(6);
                if (ui::Button("yAmethxst on X", 0.f)) OpenUrl("https://x.com/yAmethxst");
                if (ui::Button("Discord", 0.f)) OpenUrl("https://amethxst.dev/discord");
            }
            ui::EndPanel();
            if (ui::BeginPanel("##ab_b", kC, "CREDITS"))
            {
                ui::Caption("yAmethxst - the tool.\nps4debug-NG by OpenSourcerer, maintained by Pharaoh2k (GPL-3.0).\nGoldHEN by SiSTRo.\nafterglow by well0nez/m0zz.\nlibdebug by golden.\nData lists: gta-v-data-dumps.");
                ui::Gap(4);
                ui::Caption("Use it at your own risk. Not affiliated with Rockstar Games, Take-Two Interactive or Sony.", theme::dimmer);
            }
            ui::EndPanel();
        }
    }

    // ------------------------------------------------------------------------------------------------
    // Chrome: header, background FX, footer, toasts, confirm dialog
    // ------------------------------------------------------------------------------------------------
    struct PageDef { const char* title; const char* desc; void (*draw)(); };
    const PageDef kPages[] = {
        { "Main", "Connection & quick actions", PageMain },
        { "Outfits", "Slots, components, export", PageOutfits },
        { "Properties", "Own the online properties", PageProperties },
        { "Unlocker", "Unlock all, stats, lists", PageStats },
        { "Players", "Roster & copy car", PagePlayers },
        { "Vehicles", "Garage editor, packs", PageVehicles },
        { "Tinker", "TinkerScripts feature port", PageTinker },
        { "Overlay", "Game UI colour", PageOverlay },
        { "Settings", "Theme & interface", PageSettings },
    };
    constexpr int kPageCount = (int)(sizeof(kPages) / sizeof(kPages[0]));

    void DrawMark(ImDrawList* dl, ImVec2 c, float r, ImU32 col)
    {
        const float th = r * 0.30f;
        dl->PathArcTo(c, r - th * 0.5f, IM_PI * 0.5f + 0.62f, IM_PI * 2.5f - 0.62f, 40);
        dl->PathStroke(col, 0, th);
        const ImU32 w = IM_COL32(240, 243, 250, 255);
        const float lw = r * 0.2f;
        dl->AddLine(c + ImVec2(-r * 0.40f, r * 0.50f), c + ImVec2(0.f, -r * 0.46f), w, lw);
        dl->AddLine(c + ImVec2(0.f, -r * 0.46f), c + ImVec2(r * 0.40f, r * 0.50f), w, lw);
        dl->AddLine(c + ImVec2(-r * 0.20f, r * 0.12f), c + ImVec2(r * 0.20f, r * 0.12f), w, lw * 0.8f);
    }

    struct Particle { float x, y, s, v, ph; };
    std::vector<Particle> particles;

    void DrawFx(ImDrawList* dl)
    {
        if (fxMode == 0) return;
        const int n = 20 + fxDensity * 2;
        if ((int)particles.size() != n)
        {
            particles.resize(n);
            for (Particle& p : particles)
            {
                p.x = (float)rand() / RAND_MAX; p.y = (float)rand() / RAND_MAX;
                p.s = 0.5f + (float)rand() / RAND_MAX * 1.8f; p.v = 0.02f + (float)rand() / RAND_MAX * 0.07f; p.ph = (float)rand() / RAND_MAX * 6.28f;
            }
        }
        const float dt = GetIO().DeltaTime, t = (float)GetTime();
        dl->PushClipRect(kContent.Min, kContent.Max, true);
        for (Particle& p : particles)
        {
            const float w = kContent.GetWidth(), h = kContent.GetHeight();
            ImVec2 pos(kContent.Min.x + p.x * w, kContent.Min.y + p.y * h);
            if (fxMode == 1)   // stars: twinkle in place
            {
                const float a = 0.25f + 0.55f * (0.5f + 0.5f * sinf(t * (0.6f + p.v * 10.f) + p.ph));
                dl->AddCircleFilled(pos, p.s, ui::Col(ui::Mix(theme::text, theme::accent, 0.25f), a * 0.55f), 8);
            }
            else if (fxMode == 2)   // embers: rise and sway
            {
                p.y -= p.v * dt * 1.4f; p.x += sinf(t + p.ph) * dt * 0.01f;
                if (p.y < -0.02f) { p.y = 1.02f; p.x = (float)rand() / RAND_MAX; }
                const float a = ImClamp(p.y * 1.4f, 0.f, 1.f);
                dl->AddCircleFilled(pos, p.s * 1.2f, ui::Col(theme::accent, 0.5f * a), 8);
                dl->AddCircleFilled(pos, p.s * 2.6f, ui::Col(theme::accent, 0.08f * a), 10);
            }
            else   // rain: fall as streaks
            {
                p.y += p.v * dt * 7.f;
                if (p.y > 1.02f) { p.y = -0.02f; p.x = (float)rand() / RAND_MAX; }
                dl->AddLine(pos, pos + ImVec2(-2.f, 8.f + p.s * 4.f), ui::Col(ui::Mix(theme::dim, theme::accent, 0.3f), 0.28f), 1.f);
            }
        }
        dl->PopClipRect();
    }

    bool HeaderButton(int kind, ImVec2 c, ImDrawList* dl)
    {
        ImGui::SetCursorScreenPos(c - ImVec2(11, 11));
        ImGui::PushID(kind);
        const bool clicked = ImGui::InvisibleButton("##hb", ImVec2(22, 22));
        const bool hov = ImGui::IsItemHovered();
        ImGui::PopID();
        const ImVec4 col = hov ? (kind == 2 ? theme::bad : theme::text) : theme::dim;
        if (hov) dl->AddRectFilled(c - ImVec2(11, 11), c + ImVec2(11, 11), ui::Col(kind == 2 ? theme::bad : theme::field_hi, 0.25f), 6.f);
        if (kind == 1) dl->AddLine(c + ImVec2(-5, 3), c + ImVec2(5, 3), ui::Col(col), 1.6f);
        else { dl->AddLine(c + ImVec2(-5, -5), c + ImVec2(5, 5), ui::Col(col), 1.6f); dl->AddLine(c + ImVec2(-5, 5), c + ImVec2(5, -5), ui::Col(col), 1.6f); }
        return clicked;
    }

    void DrawFooter(ImDrawList* dl)
    {
        const ImRect& f = kFooter;
        dl->AddRectFilled(f.Min, f.Max, ui::Col(theme::panel, ui::bg_opacity), 6.f);
        dl->AddRect(f.Min, f.Max, ui::Col(theme::border, 0.6f), 6.f);
        const ImVec4 col = st.busy ? theme::warn : (lastOk ? theme::good : theme::bad);
        dl->AddCircleFilled(ImVec2(f.Min.x + 16.f, f.GetCenter().y), 4.f, ui::Col(col), 12);
        std::string text = st.busy ? ("Working: " + st.title) : lastMsg;
        if (st.busy && progTotal > 0) text += "   " + std::to_string(progDone) + "/" + std::to_string(progTotal);
        dl->PushClipRect(f.Min + ImVec2(28, 0), ImVec2(f.Min.x + 560.f, f.Max.y), true);
        ui::Text(dl, fonts::sm, ImVec2(f.Min.x + 28.f, f.GetCenter().y - fonts::sm->FontSize * 0.5f), ui::Col(theme::text), text.c_str());
        dl->PopClipRect();

        const float bx0 = f.Min.x + 580.f, bx1 = f.Max.x - 120.f;
        const ImVec2 sp(bx0, f.GetCenter().y - 3.f);
        SetCursorScreenPos(sp);
        ui::ProgressBar(progTotal > 0 ? (float)progDone / (float)progTotal : 0.f, bx1 - bx0, 6.f, st.busy && progTotal == 0);

        SetCursorScreenPos(ImVec2(f.Max.x - 108.f, f.Min.y + 2.f));
        if (ui::Button("Cancel", 100.f, false, true, st.busy)) core.Send("cancel");
    }

    void DrawToasts()
    {
        const double now = GetTime();
        ImDrawList* dl = GetForegroundDrawList();
        float y = app::kHeight - 60.f;
        for (int i = (int)toasts.size() - 1; i >= 0; i--)
        {
            const double age = now - toasts[i].t0;
            if (age > 4.0) { toasts.erase(toasts.begin() + i); continue; }
            const float a = (float)ImClamp(age < 0.25 ? age / 0.25 : (4.0 - age) / 0.6, 0.0, 1.0);
            const ImVec2 ts = ui::TextSize(fonts::text, toasts[i].text.c_str());
            const float w = ImMin(ts.x + 38.f, 520.f), h = 34.f;
            const ImVec2 p0(app::kWidth - 28.f - w, y - h), p1(app::kWidth - 28.f, y);
            dl->AddRectFilled(p0 + ImVec2(0, 3), p1 + ImVec2(0, 3), IM_COL32(0, 0, 0, (int)(80 * a)), 8.f);
            dl->AddRectFilled(p0, p1, ui::Col(theme::panel, 0.97f * a), 8.f);
            dl->AddRect(p0, p1, ui::Col(toasts[i].col, 0.6f * a), 8.f);
            dl->AddRectFilled(p0 + ImVec2(0, 6), ImVec2(p0.x + 3.f, p1.y - 6), ui::Col(toasts[i].col, a), 2.f);
            dl->PushClipRect(p0, p1, true);
            ui::Text(dl, fonts::text, ImVec2(p0.x + 16.f, p0.y + (h - ts.y) * 0.5f), ui::Col(theme::text, a), toasts[i].text.c_str());
            dl->PopClipRect();
            y -= h + 8.f;
        }
    }

    void DrawConfirm()
    {
        if (confirm.request) { OpenPopup("##confirm"); confirm.request = false; confirm.open = true; }
        if (!confirm.open) return;
        SetNextWindowPos(ImVec2(app::kWidth * 0.5f, app::kHeight * 0.5f), ImGuiCond_Always, ImVec2(0.5f, 0.5f));
        SetNextWindowSize(ImVec2(440.f, 0.f));
        PushStyleVar(ImGuiStyleVar_WindowPadding, ImVec2(20.f, 18.f));
        PushStyleVar(ImGuiStyleVar_WindowRounding, 10.f);
        PushStyleVar(ImGuiStyleVar_WindowBorderSize, 1.f);
        PushStyleColor(ImGuiCol_PopupBg, theme::panel);
        PushStyleColor(ImGuiCol_Border, ui::Mix(theme::border, theme::accent, 0.4f));
        PushStyleColor(ImGuiCol_ModalWindowDimBg, ImVec4(0, 0, 0, 0.55f));
        if (BeginPopupModal("##confirm", nullptr, ImGuiWindowFlags_NoTitleBar | ImGuiWindowFlags_AlwaysAutoResize | ImGuiWindowFlags_NoMove))
        {
            PushFont(fonts::bold); TextUnformatted(confirm.title.c_str()); PopFont();
            ui::Gap(4);
            ui::Caption(confirm.body.c_str());
            ui::Gap(10);
            if (ui::Button("Apply", 188.f, true))
            {
                std::function<void()> go = confirm.go;
                confirm.open = false; CloseCurrentPopup();
                if (go) go();
            }
            SameLine(0, 10.f);
            if (ui::Button("Cancel", 188.f)) { confirm.open = false; CloseCurrentPopup(); }
            EndPopup();
        }
        PopStyleColor(3);
        PopStyleVar(3);
    }
}

// ----------------------------------------------------------------------------------------------------
// Public
// ----------------------------------------------------------------------------------------------------
namespace app
{
    void Init()
    {
        LoadSettings();
        demo = strstr(GetCommandLineA(), "--demo") != nullptr;
#ifndef ARISE_RELEASE
        // Re-open the banner image that was picked last time so the preview is there on start.
        if (opt.banner && !bannerPath.empty())
            BannerLoad(bannerFrame);
#endif
        if (demo)
        {
            st.ps4 = st.game = true; st.fw = "FW 14.00"; st.titleId = "PPSA01721 (EU)"; st.patch = "Patch 1.57"; st.preflight = "Preflight OK"; opt.slot = 0;
            const char* n[] = { "Casual", "Heist crew", "Beach day", "Night club", "Tux", "Racing", "Pilot", "Biker", "Gym", "Winter", "Arena", "Suit 2", "Sunday", "", "", "", "", "", "", "" };
            for (const char* x : n) outNames.push_back(x);
            for (int i = 0; i < 32; i++) outParts[i] = (i * 7) % 15;
            players = { { 0, "yAmethxst", "Deluxo", true, 200, 200, 0 }, { 1, "NightOwl", "", false, 174, 200, 112 }, { 2, "SkyRider", "Buzzard", false, 200, 200, 341 }, { 3, "Rogue_77", "Zentorno", false, 88, 200, 905 } };
            gZones = { { "property:3", "Eclipse Towers (3/10)", 3 }, { "property:7", "Del Perro Heights (1/2)", 1 }, { "saved_garage", "All saved garage cars", 4 }, { "world", "World / not in a garage", 0, true } };
            gSaved = { { 3, "Eclipse Towers (3/10)", 7 }, { 7, "Del Perro Heights (1/2)", 1 } };
            zoneSel = "property:3"; gInfo = "42 live vehicles, 3 in detected garages. Player inside Eclipse Towers."; gCatalog = "Demo catalog.";
            gSavedInfo = "Saved garages: 2 properties, 4 cars.";
            propRows = { { "house", "Apartment / house", 27, 0, 0, 1, 85, true }, { "multi1", "Second home 1", 4, 0, 0, 1, 85, true },
                { "multi8", "Second home 8", 48, 31500, 0, 1, 85, true }, { "office", "Executive office", 90, 0, 0, 87, 90, true },
                { "clubhouse", "Clubhouse", 0, 0, 0, 91, 102, true },
                { "offgar1", "Office garage 1", 103, 0, 0, 103, 112, true }, { "iewarehouse", "Vehicle warehouse (Import/Export)", 0, 0, 0, 115, 115, true },
                { "mansion", "Mansion", 129, 0, 0, 129, 129, true } };
            propRows[7].ids = { 129 };
            propRows[7].upgrades = { 2, 2, 2, 2, 2, 2, 2, 2, 2, 2 };
            propRows[5].ids = { 103, 106, 109, 112 };
            propRows[3].upgrades = { 1, 1, 1, 1, 1 };
            propRowSel = 0; propId = 27;
            propSession = "Local player index 0, home property id 27; businesses in session: 5 = id 90";
            propDumpHead = "GTA V Patch 1.57 - 148 property stats, live stat table found";
            propDumpTable = true;
            propDumpPath = FcHome() + "\\prop_indexes.txt";
            propDump =
                "ARISE - RTM  PROPERTY STAT INDEX DUMP\n"
                "Game: GTA V Patch 1.57  CUSA00411 (EU)  PID 74\n"
                "Character: 1 (MP0) - detected as the character the game is playing\n\n"
                "Live stat table: FOUND at entry 3230 (block 10).\n"
                "  LIVE = the entry index on this exact build (the value the game passes to\n"
                "  _GET_STAT_HASH_FOR_CHARACTER_STAT). REF = the 1.73 reference index.\n\n"
                "[office] Executive office\n"
                "office      owner             MP0_prop_office                      3230   3230  0x4A1F3C2D       90       0\n"
                "office      value             MP0_prop_office_value                3231   3231  0x8B2C4D1E        0       0\n"
                "office      upgrade           MP0_prop_office_personnel            3225   3225  0x1C3D5E2F        1       0\n\n"
                "[mansion] Mansion\n"
                "mansion     owned             (name unknown, index 10876)        10876  10876  0xA2C5EDB0        1       0\n"
                "mansion     upgrade           (name unknown, index 10877)        10877  10877  0x4F57D184        2       0\n\n"
                "[autoshop] Auto shop\n"
                "autoshop    owner             MP0_prop_auto_shop                   9624   9624  0x6F4A2B3C        0       0\n\n"
                "SUMMARY\n"
                "  148 property stats listed.\n"
                "  MP0 readable: 146, MP1 readable: 146.\n"
                "  Matched to the live Patch 1.57 table: 148.\n";
            gVehs = { { 1, "Zentorno", "SUPER", "", 0.f }, { 2, "Deluxo", "SPORTS CLASSICS", "", 0.f }, { 3, "Buzzard", "saved garage", "Stored in Eclipse Towers slot 3 (not spawned).", -1.f, true } };
            ResetSettings();

            // Filled-in editor so the colour / mod / light panels show real values in the demo.
            SetBuf(plateBuf, sizeof plateBuf, "DEMO1234");
            wheelType = 7; windowTint = 2;
            colourVal[0] = 12; colourVal[1] = 0; colourVal[2] = 4; colourVal[3] = 156;
            for (int slot = 0; slot < 49; slot++) modCounts[slot] = (slot % 3 == 0) ? 8 : 0;
            modCounts[18] = modCounts[20] = modCounts[22] = 2;
            modVal[0] = 2; modVal[11] = 4; modVal[12] = 3; modVal[14] = 6; modVal[15] = 2;
            modVal[18] = 1; modVal[22] = 1; modVal[23] = 5; modVal[27] = 3; modVal[48] = 1;
            perfVal[2] = 2;                 // electric blue headlights
            SyncPerfFromMods();
            vbTurbo = vbXenon = true;
            vbWriteNeon = true; vbNeon[0] = vbNeon[3] = true; neonR = 255; neonB = 255;
            hudRows = {
                { 9, "Blue", 36, 110, 199, 255 }, { 10, "Blue light", 86, 155, 230, 255 }, { 11, "Blue dark", 20, 70, 135, 255 },
                { 61, "Menu blue", 44, 90, 160, 255 }, { 63, "Menu blue extra dark", 26, 55, 110, 255 }, { 69, "Menu highlight", 58, 120, 200, 255 },
                { 116, "Freemode", 54, 110, 180, 255 }, { 123, "Freemode dark", 34, 74, 130, 255 }, { 127, "Item highlight", 68, 130, 210, 255 },
                { 134, "North blue", 0, 90, 160, 255 }, { 164, "North blue official", 0, 72, 140, 255 },
            };
            hudLoaded = true;
            hudNote = "Demo palette - nothing was read from a console.";
            PushLog("Demo mode: fake data, nothing is sent to a console.");
        }
        ui::ApplyStyle();
        if (demo)
        {
            PushLog("Demo mode: no core is started, nothing can be sent here.");
            return;
        }
        std::string err;
        if (!core.Start(err)) { coreError = err; PushLog(err); }
        else
        {
            PushLog("Core started.");
            Req("hello");
            Req("unlocker_info", Json::Object(), [](const Json& r) {
                unl.i = (int)r.get("int").num(); unl.b = (int)r.get("bool").num();
                unl.pb = (int)r.get("pbool").num(); unl.pi = (int)r.get("pint").num();
                unl.total = unl.i + unl.b + unl.pb + unl.pi;
                unl.notes.clear();
                for (const Json& n : r.get("notes").a) unl.notes.push_back(n.str());
            });
        }
    }

    void Shutdown()
    {
        SaveSettings();
#ifndef ARISE_RELEASE
        BannerReleasePreview();
#endif
        core.Stop();
    }

    Requests Frame()
    {
        Requests req;
        PumpCore();

        // Auto-apply the chosen UI colour once per connection. The flag comes from the state event,
        // so this waits out the preflight (busy) window before touching the palette.
        if (hudApplyOnConnect)
        {
            if (!hudAuto)
                hudApplyOnConnect = false;
            else if (CanRun())
            {
                hudApplyOnConnect = false;
                HudSyncFromHex();
                if (hudHexOk)
                {
                    hudNote = "GTA connected - applying the game UI colour.";
                    ApplyHudColour();
                }
                else
                    hudNote = "GTA connected, but the hex colour in the Overlay page is not valid.";
            }
        }

        UpdateLayout();

        // The Tinker loops have to run even when another page is open, so tick them from the frame
        // pump instead of the page body. 200 ms keeps the RPC round trips cheap.
        if (CanRun() && TinkerNeedsTick() && GetTime() >= tinkerNextTick)
        {
            tinkerNextTick = GetTime() + 0.2;
            Json ta = Json::Object();
            ta["slot"] = opt.slot >= 0 ? opt.slot : 0;
            Req("tinker_tick", ta);
        }

        if (coreDead && core.Running() == false && coreError.empty()) coreError = "The core process ended. Restart the app.";

        SetNextWindowPos(ImVec2(0, 0));
        SetNextWindowSize(ImVec2(kWidth, kHeight));
        Begin("##arise", nullptr, ImGuiWindowFlags_NoDecoration | ImGuiWindowFlags_NoMove | ImGuiWindowFlags_NoBringToFrontOnFocus |
            ImGuiWindowFlags_NoSavedSettings | ImGuiWindowFlags_NoScrollWithMouse | ImGuiWindowFlags_NoBackground);

        ImDrawList* bg = GetBackgroundDrawList();
        const float rd = ui::rounding + 2.f;
        bg->AddRectFilled(ImVec2(0, 0), ImVec2(kWidth, kHeight), ui::Col(ui::Mix(theme::window, ImVec4(0, 0, 0, 1), 0.45f)));
        for (const ImRect& r : { kHeader, kContent })
        {
            bg->AddRectFilled(r.Min + ImVec2(0, 3), r.Max + ImVec2(0, 3), IM_COL32(0, 0, 0, 70), rd);
            bg->AddRectFilled(r.Min, r.Max, ui::Col(theme::window, ui::bg_opacity), rd);
            bg->AddRect(r.Min, r.Max, ui::Col(theme::border, 0.7f), rd);
        }
        ui::PanelFrame(ui::chrome.tab_strip);
        DrawFx(bg);

        ImDrawList* dl = GetWindowDrawList();
        const float hy = kHeader.GetCenter().y;

        // accent glow along the bottom edge of the header
        if (glow)
        {
            const float pulse = 0.55f + 0.45f * sinf((float)GetTime() * 1.6f);
            const ImVec2 a(kHeader.Min.x + 14.f, kHeader.Max.y - 2.f), b(kHeader.Max.x - 14.f, kHeader.Max.y - 1.f);
            const ImU32 c0 = ui::Col(theme::accent, 0.f), c1 = ui::Col(theme::accent, 0.7f * pulse);
            const float mx = (a.x + b.x) * 0.5f;
            dl->AddRectFilledMultiColor(a, ImVec2(mx, b.y), c0, c1, c1, c0);
            dl->AddRectFilledMultiColor(ImVec2(mx, a.y), b, c1, c0, c0, c1);
        }

        // left: mark, brand, page title and breadcrumb
        float leftEdge = 0.f;
        {
            const ImVec2 lc(kHeader.Min.x + 22.f, hy);
            ui::Text(dl, fonts::brand, ImVec2(lc.x, hy - fonts::brand->FontSize * 0.5f - 1.f), ui::Col(theme::text), "FC");
            const float sx = lc.x + ui::TextSize(fonts::brand, "FC").x + 14.f;
            dl->AddLine(ImVec2(sx, hy - 14.f), ImVec2(sx, hy + 14.f), ui::Col(theme::border), 1.f);
            leftEdge = sx + 14.f;
            const char* title = kPages[activePage].title;
            ui::Text(dl, fonts::bold, ImVec2(leftEdge, hy - 17.f), ui::Col(theme::text), title);
            const char* sect = ui::chrome.crumb ? ui::chrome.crumb : kPages[activePage].desc;
            const ImVec2 t1 = ui::TextSize(fonts::sm, title);
            ui::Text(dl, fonts::sm, ImVec2(leftEdge, hy + 2.f), ui::Col(theme::accent), title);
            ui::Text(dl, fonts::sm, ImVec2(leftEdge + t1.x + 4.f, hy + 2.f), ui::Col(theme::dim), ">");
            ui::Text(dl, fonts::sm, ImVec2(leftEdge + t1.x + 16.f, hy + 2.f), ui::Col(theme::text), sect);
            leftEdge += 150.f;
        }

        // right: window buttons and connection chips
        const float btnX = kHeader.Max.x - 24.f;
        bool overHeaderItem = false;
        if (HeaderButton(2, ImVec2(btnX, hy), dl)) req.close = true;
        overHeaderItem |= IsItemHovered();
        if (HeaderButton(1, ImVec2(btnX - 28.f, hy), dl)) req.minimize = true;
        overHeaderItem |= IsItemHovered();
        float chipX = btnX - 58.f;
        {
            const char* gtxt = st.game ? "GTA V" : "GTA V off";
            const char* ptxt = st.ps4 ? "PS5" : "PS5 off";
            const float gw = ui::TextSize(fonts::sm, gtxt).x + 32.f, pw = ui::TextSize(fonts::sm, ptxt).x + 32.f;
            ui::Chip(dl, ImVec2(chipX - gw, hy - 11.f), gtxt, st.game ? theme::good : theme::dimmer);
            ui::Chip(dl, ImVec2(chipX - gw - pw - 8.f, hy - 11.f), ptxt, st.ps4 ? theme::good : theme::dimmer);
            chipX -= gw + pw + 24.f;
        }

        // center: one tab per page
        {
            float total = 0.f; float widths[kPageCount];
            for (int i = 0; i < kPageCount; i++) { widths[i] = ui::TextSize(fonts::bold, kPages[i].title).x + 26.f; total += widths[i]; }
            float x = ImMax(leftEdge, (leftEdge + chipX) * 0.5f - total * 0.5f);
            for (int i = 0; i < kPageCount; i++)
            {
                SetCursorScreenPos(ImVec2(x, hy - 18.f));
                PushID(i);
                if (InvisibleButton("##tab", ImVec2(widths[i], 36.f))) page = i;
                const bool hov = IsItemHovered();
                const ImGuiID id = GetItemID();
                PopID();
                overHeaderItem |= hov;
                float& a = ui::Anim(id); a = ImLerp(a, page == i ? 1.f : 0.f, ui::animations ? ui::Dt() * 14.f : 1.f);
                float& h = ui::Anim(id, 1); h = ImLerp(h, hov ? 1.f : 0.f, ui::Dt() * 14.f);
                if (a > 0.01f || h > 0.01f)
                    dl->AddRectFilled(ImVec2(x, hy - 15.f), ImVec2(x + widths[i], hy + 15.f), ui::Col(theme::accent, 0.10f * a + 0.05f * h), 8.f);
                const ImVec2 ts = ui::TextSize(fonts::bold, kPages[i].title);
                ui::Text(dl, fonts::bold, ImVec2(x + (widths[i] - ts.x) * 0.5f, hy - ts.y * 0.5f - 1.f),
                    ui::Col(ui::Mix(ui::Mix(theme::dim, theme::text, h * 0.6f), theme::accent, a * 0.85f)), kPages[i].title);
                if (a > 0.01f)
                    dl->AddRectFilled(ImVec2(x + widths[i] * 0.5f - 10.f * a, hy + 13.f), ImVec2(x + widths[i] * 0.5f + 10.f * a, hy + 15.f), ui::Col(theme::accent, a), 1.f);
                x += widths[i];
            }
        }

        if (IsMouseClicked(0) && GetMousePos().y < kHeader.Max.y && GetMousePos().y > 0 && !overHeaderItem) req.drag = true;

        ui::chrome.pills_drawn = false;
        BannerWatchTick();
        if (ui::animations)
        {
            pageAlpha = ImLerp(pageAlpha, page == activePage ? 1.f : 0.f, 16.f * ui::Dt());
            if (pageAlpha < 0.03f) activePage = page;
        }
        else { activePage = page; pageAlpha = 1.f; }

        // content: page drawn into channel 1, then the frames of the cards it used behind it
        PushStyleVar(ImGuiStyleVar_Alpha, pageAlpha);
        ui::chrome.used_panels.clear();
        dl->ChannelsSplit(2);
        dl->ChannelsSetCurrent(1);
        if (!coreError.empty())
        {
            if (ui::BeginPanel("##err", kFull, "CORE NOT RUNNING")) { ui::Caption(coreError.c_str(), theme::bad); }
            ui::EndPanel();
        }
        else
            kPages[activePage].draw();
        if (!ui::chrome.pills_drawn)
        {
            const char* only[] = { kPages[activePage].title };
            int single = 0;
            SetCursorScreenPos(ui::chrome.tab_strip.Min);
            ui::Pills(only, 1, &single);
            ui::chrome.crumb = kPages[activePage].desc;
        }
        dl->ChannelsSetCurrent(0);
        for (const ImRect& r : ui::chrome.used_panels) ui::PanelFrame(r);
        dl->ChannelsMerge();
        PopStyleVar();

        DrawFooter(dl);
        DrawConfirm();
        End();
        DrawToasts();
        return req;
    }
}
