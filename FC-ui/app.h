#pragma once

namespace app
{
    constexpr float kWidth = 1120.f;
    constexpr float kHeight = 760.f;

    struct Requests
    {
        bool close = false;
        bool minimize = false;
        bool drag = false;
    };

    void Init();
    Requests Frame();
    void Shutdown();

    // The Direct3D 11 device the window renders with (main.cpp). The banner preview builds its
    // texture on this device, so the UI can show the image before it is exported.
    void* D3DDevice();
}
