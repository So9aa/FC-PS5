#include "core_client.h"
#include <windows.h>

static std::string ExeDir()
{
    char path[MAX_PATH];
    GetModuleFileNameA(nullptr, path, MAX_PATH);
    std::string p = path;
    size_t cut = p.find_last_of("\\/");
    return cut == std::string::npos ? "." : p.substr(0, cut);
}

static bool Exists(const std::string& p) { return GetFileAttributesA(p.c_str()) != INVALID_FILE_ATTRIBUTES; }

// ---- embedded payload -------------------------------------------------------------------------------
static bool HasPayload(const unsigned char*& data, size_t& size)
{
    HRSRC r = FindResourceW(nullptr, L"FCPAYLOAD", RT_RCDATA);
    if (!r) return false;
    HGLOBAL g = LoadResource(nullptr, r);
    data = (const unsigned char*)LockResource(g);
    size = SizeofResource(nullptr, r);
    return data && size > 8 && memcmp(data, "FCP1", 4) == 0;
}

static void MakeDirs(const std::string& path)
{
    for (size_t i = 3; i < path.size(); i++)
        if (path[i] == '\\' || path[i] == '/') CreateDirectoryA(path.substr(0, i).c_str(), nullptr);
    CreateDirectoryA(path.c_str(), nullptr);
}

// A running worker keeps its own image locked, so writing the new build over it fails. Renaming the
// old image out of the way is allowed, which lets an update land while the previous run is still up.
// Each backup gets a unique name: a previous backup may itself still be a running image, and
// MOVEFILE_REPLACE_EXISTING cannot overwrite a locked file.
static bool WriteWhole(const std::string& full, const unsigned char* data, unsigned size)
{
    if (FILE* f = fopen(full.c_str(), "wb")) { fwrite(data, 1, size, f); fclose(f); return true; }

    for (int i = 0; i < 100; i++)
    {
        const std::string old = full + ".old" + (i ? std::to_string(i) : "");
        if (Exists(old)) continue;
        if (!MoveFileExA(full.c_str(), old.c_str(), 0)) return false;
        if (FILE* f = fopen(full.c_str(), "wb")) { fwrite(data, 1, size, f); fclose(f); return true; }
        return false;
    }
    return false;
}

std::string FcHome()
{
    static std::string home;
    static bool done = false;
    if (done) return home;
    done = true;
    const unsigned char* data; size_t size;
    if (!HasPayload(data, size)) { home = ExeDir(); return home; }

    char base[MAX_PATH];
    DWORD n = GetEnvironmentVariableA("LOCALAPPDATA", base, MAX_PATH);
    home = (n ? std::string(base) : ExeDir()) + "\\FC";
    MakeDirs(home);

    // Re-extract only when this exe carries a different payload (size + checksum).
    unsigned long long h = 1469598103934665603ULL;
    for (size_t i = 0; i < size; i += 97) h = (h ^ data[i]) * 1099511628211ULL;
    char stamp[64];
    snprintf(stamp, sizeof stamp, "%zu-%llx", size, h);
    const std::string stampPath = home + "\\.stamp";
    char old[64] = {};
    if (FILE* f = fopen(stampPath.c_str(), "rb")) { fread(old, 1, sizeof old - 1, f); fclose(f); }
    if (strcmp(old, stamp) == 0) return home;

    size_t p = 4;
    unsigned count; memcpy(&count, data + p, 4); p += 4;
    bool ok = true;
    for (unsigned i = 0; i < count && p + 2 <= size; i++)
    {
        unsigned short pl; memcpy(&pl, data + p, 2); p += 2;
        std::string rel((const char*)data + p, pl); p += pl;
        unsigned sz; memcpy(&sz, data + p, 4); p += 4;
        for (char& c : rel) if (c == '/') c = '\\';
        const std::string full = home + "\\" + rel;
        size_t cut = full.find_last_of('\\');
        if (cut != std::string::npos) MakeDirs(full.substr(0, cut));
        if (!WriteWhole(full, data + p, sz)) ok = false;
        p += sz;
    }
    // Only record "up to date" when every file landed. A locked worker used to let this stamp be
    // written after a failed write, so the stale exe was never replaced on the next launch.
    if (ok)
    {
        if (FILE* f = fopen(stampPath.c_str(), "wb")) { fwrite(stamp, 1, strlen(stamp), f); fclose(f); }
    }
    return home;
}

bool CoreClient::Start(std::string& error)
{
    const std::string dir = ExeDir();
    const std::string home = FcHome();
    const char* name = "Arise - RTM.exe";
    const std::string candidates[] = {
        home + "\\" + name,
        dir + "\\" + name,
        dir + "\\..\\bin\\Release\\net481\\" + name,
        dir + "\\..\\bin\\Debug\\net481\\" + name,
        dir + "\\..\\..\\bin\\Release\\net481\\" + name,
        dir + "\\..\\..\\bin\\Debug\\net481\\" + name,
        dir + "\\core\\" + name,
        dir + "\\..\\core\\" + name,
    };
    std::string exe;
    for (const std::string& c : candidates)
        if (Exists(c)) { exe = c; break; }
    if (exe.empty())
    {
        error = "Core not found (Arise - RTM.exe). Build the C# project and put it next to this exe or in ..\\core.";
        return false;
    }

    SECURITY_ATTRIBUTES sa = { sizeof sa, nullptr, TRUE };
    HANDLE inRead = nullptr, inWrite = nullptr, outRead = nullptr, outWrite = nullptr;
    if (!CreatePipe(&inRead, &inWrite, &sa, 0) || !CreatePipe(&outRead, &outWrite, &sa, 0))
    {
        error = "Cannot create pipes.";
        return false;
    }
    SetHandleInformation(inWrite, HANDLE_FLAG_INHERIT, 0);
    SetHandleInformation(outRead, HANDLE_FLAG_INHERIT, 0);

    STARTUPINFOA si = {};
    si.cb = sizeof si;
    si.dwFlags = STARTF_USESTDHANDLES;
    si.hStdInput = inRead;
    si.hStdOutput = outWrite;
    si.hStdError = GetStdHandle(STD_ERROR_HANDLE);
    PROCESS_INFORMATION pi = {};

    std::string cmd = "\"" + exe + "\" --core";
    std::string cwd = exe.substr(0, exe.find_last_of("\\/"));
    if (!CreateProcessA(nullptr, &cmd[0], nullptr, nullptr, TRUE, CREATE_NO_WINDOW, nullptr, cwd.c_str(), &si, &pi))
    {
        error = "Cannot start the core (error " + std::to_string(GetLastError()) + ").";
        CloseHandle(inRead); CloseHandle(inWrite); CloseHandle(outRead); CloseHandle(outWrite);
        return false;
    }
    CloseHandle(pi.hThread);
    CloseHandle(inRead);
    CloseHandle(outWrite);
    hProcess = pi.hProcess;
    hWriteIn = inWrite;
    hReadOut = outRead;
    running = true;
    reader = std::thread(&CoreClient::ReaderLoop, this);
    return true;
}

void CoreClient::Stop()
{
    if (!running.exchange(false) && !hProcess)
        return;
    if (hWriteIn) { CloseHandle((HANDLE)hWriteIn); hWriteIn = nullptr; }   // EOF on stdin ends the core
    if (hProcess)
    {
        if (WaitForSingleObject((HANDLE)hProcess, 1500) == WAIT_TIMEOUT)
            TerminateProcess((HANDLE)hProcess, 0);
        CloseHandle((HANDLE)hProcess);
        hProcess = nullptr;
    }
    if (reader.joinable()) reader.join();
    if (hReadOut) { CloseHandle((HANDLE)hReadOut); hReadOut = nullptr; }
}

int CoreClient::Send(const char* cmd, Json args)
{
    if (!hWriteIn) return 0;
    const int id = nextId.fetch_add(1) + 1;   // atomic: Send runs on the UI thread, but never rely on ++
    args["id"] = id;
    args["cmd"] = cmd;
    std::string line = args.dump() + "\n";
    // Write the FULL line: pipes can take writes in chunks, and a partial write would leave the
    // core waiting mid-line forever. Return 0 (no callback registered) on failure.
    const char* p = line.data();
    size_t left = line.size();
    while (left > 0)
    {
        DWORD chunk = (DWORD)left;
        if (chunk > 0x10000) chunk = 0x10000;
        DWORD written = 0;
        if (!WriteFile((HANDLE)hWriteIn, p, chunk, &written, nullptr) || written == 0)
            return 0;
        p += written;
        left -= written;
    }
    return id;
}

void CoreClient::Poll(std::deque<Json>& out)
{
    std::lock_guard<std::mutex> g(lock);
    while (!inbox.empty()) { out.push_back(std::move(inbox.front())); inbox.pop_front(); }
}

void CoreClient::ReaderLoop()
{
    char buf[8192];
    DWORD got = 0;
    while (ReadFile((HANDLE)hReadOut, buf, sizeof buf, &got, nullptr) && got > 0)
    {
        pending.append(buf, got);
        size_t nl;
        while ((nl = pending.find('\n')) != std::string::npos)
        {
            std::string line = pending.substr(0, nl);
            pending.erase(0, nl + 1);
            if (!line.empty() && line.back() == '\r') line.pop_back();
            if (line.empty()) continue;
            Json j;
            if (Json::Parse(line, j))
            {
                std::lock_guard<std::mutex> g(lock);
                inbox.push_back(std::move(j));
            }
            else
            {
                // Broken frame - keep a trace instead of dropping it silently.
                Json bad = Json::Object();
                bad["ev"] = "log";
                bad["msg"] = "Core sent an unparsable line (" + std::to_string(line.size()) + " bytes): " + line.substr(0, 120);
                std::lock_guard<std::mutex> g(lock);
                inbox.push_back(std::move(bad));
            }
        }
    }
    Json dead = Json::Object();
    dead["ev"] = "dead";
    std::lock_guard<std::mutex> g(lock);
    inbox.push_back(dead);
    running = false;
}
