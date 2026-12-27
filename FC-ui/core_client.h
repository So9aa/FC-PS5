// Spawns "Arise - RTM.exe --core" and talks to it over stdin/stdout, one JSON object per line.
#pragma once
#include "json.h"
#include <atomic>
#include <deque>
#include <functional>
#include <mutex>
#include <string>
#include <thread>

class CoreClient
{
public:
    ~CoreClient() { Stop(); }

    // Looks for the core next to this exe, then in ..\bin\Release / ..\bin\Debug. Returns false with a reason in error.
    bool Start(std::string& error);
    void Stop();
    bool Running() const { return running.load(); }

    // Fire a command. The reply arrives later as an {"ev":"result","id":N} message from Poll().
    int Send(const char* cmd, Json args = Json::Object());

    // Drains messages received since the last call (call from the UI thread).
    void Poll(std::deque<Json>& out);

private:
    void ReaderLoop();

    void* hProcess = nullptr;
    void* hWriteIn = nullptr;
    void* hReadOut = nullptr;
    std::thread reader;
    std::atomic<bool> running{ false };
    std::mutex lock;
    std::deque<Json> inbox;
    std::string pending;
    std::atomic<int> nextId{ 1 };
};

// Folder holding the worker exe and its data: %LOCALAPPDATA%\FC, filled from the payload embedded in this exe
// (falls back to the exe folder when the exe was built without a payload).
std::string FcHome();
