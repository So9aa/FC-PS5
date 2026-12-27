// Arise - RTM front end: borderless Win32 + D3D11 window running the ImGui menu (targetgui look).
#include <windows.h>
#include <windowsx.h>
#include <d3d11.h>
#include <dwmapi.h>
#include <string>
#include "imgui.h"
#include "backends/imgui_impl_win32.h"
#include "backends/imgui_impl_dx11.h"
#include "ui.h"
#include "app.h"
#include "core_client.h"
#include "font.h"   // lexend_regular / lexend_bold (targetgui)

#pragma comment(lib, "d3d11.lib")
#pragma comment(lib, "dwmapi.lib")
#pragma comment(lib, "comdlg32.lib")
#pragma comment(lib, "shell32.lib")

extern IMGUI_IMPL_API LRESULT ImGui_ImplWin32_WndProcHandler(HWND, UINT, WPARAM, LPARAM);

static ID3D11Device* g_dev = nullptr;
static ID3D11DeviceContext* g_ctx = nullptr;
static IDXGISwapChain* g_swap = nullptr;
static ID3D11RenderTargetView* g_rtv = nullptr;
static HWND g_hwnd = nullptr;

namespace app
{
    void* D3DDevice() { return g_dev; }
}

static void CreateRT()
{
    ID3D11Texture2D* bb = nullptr;
    g_swap->GetBuffer(0, IID_PPV_ARGS(&bb));
    g_dev->CreateRenderTargetView(bb, nullptr, &g_rtv);
    bb->Release();
}

static void CleanupRT() { if (g_rtv) { g_rtv->Release(); g_rtv = nullptr; } }

static bool InitD3D(HWND hwnd)
{
    DXGI_SWAP_CHAIN_DESC sd = {};
    sd.BufferCount = 2;
    sd.BufferDesc.Format = DXGI_FORMAT_R8G8B8A8_UNORM;
    sd.BufferUsage = DXGI_USAGE_RENDER_TARGET_OUTPUT;
    sd.OutputWindow = hwnd;
    sd.SampleDesc.Count = 1;
    sd.Windowed = TRUE;
    sd.SwapEffect = DXGI_SWAP_EFFECT_DISCARD;
    D3D_FEATURE_LEVEL fl;
    const D3D_FEATURE_LEVEL levels[] = { D3D_FEATURE_LEVEL_11_0, D3D_FEATURE_LEVEL_10_0 };
    HRESULT hr = D3D11CreateDeviceAndSwapChain(nullptr, D3D_DRIVER_TYPE_HARDWARE, nullptr, 0, levels, 2, D3D11_SDK_VERSION, &sd, &g_swap, &g_dev, &fl, &g_ctx);
    if (FAILED(hr))
        hr = D3D11CreateDeviceAndSwapChain(nullptr, D3D_DRIVER_TYPE_WARP, nullptr, 0, levels, 2, D3D11_SDK_VERSION, &sd, &g_swap, &g_dev, &fl, &g_ctx);
    if (FAILED(hr)) return false;
    CreateRT();
    return true;
}

static LRESULT CALLBACK WndProc(HWND hwnd, UINT msg, WPARAM wp, LPARAM lp)
{
    if (ImGui_ImplWin32_WndProcHandler(hwnd, msg, wp, lp)) return true;
    switch (msg)
    {
    case WM_SYSCOMMAND:
        if ((wp & 0xfff0) == SC_KEYMENU) return 0;
        break;
    case WM_DESTROY:
        PostQuitMessage(0);
        return 0;
    }
    return DefWindowProcW(hwnd, msg, wp, lp);
}

int WINAPI WinMain(HINSTANCE inst, HINSTANCE, LPSTR, int)
{
    ImGui_ImplWin32_EnableDpiAwareness();

    WNDCLASSEXW wc = { sizeof wc, CS_CLASSDC, WndProc, 0, 0, inst, LoadIconW(nullptr, IDI_APPLICATION), LoadCursorW(nullptr, IDC_ARROW), nullptr, nullptr, L"FCWindow", nullptr };
    RegisterClassExW(&wc);

    const int W = (int)app::kWidth, H = (int)app::kHeight;
    const int sx = GetSystemMetrics(SM_CXSCREEN), sy = GetSystemMetrics(SM_CYSCREEN);
    g_hwnd = CreateWindowExW(WS_EX_APPWINDOW, wc.lpszClassName, L"FC", WS_POPUP | WS_MINIMIZEBOX,
        (sx - W) / 2, (sy - H) / 2, W, H, nullptr, nullptr, inst, nullptr);

    // Rounded corners + dark frame on Windows 11; harmless elsewhere.
    int corner = 2;   // DWMWCP_ROUND
    DwmSetWindowAttribute(g_hwnd, 33, &corner, sizeof corner);

    if (!InitD3D(g_hwnd)) { MessageBoxA(nullptr, "Cannot create the Direct3D 11 device.", "FC", MB_ICONERROR); return 1; }
    ShowWindow(g_hwnd, SW_SHOWDEFAULT);
    UpdateWindow(g_hwnd);

    IMGUI_CHECKVERSION();
    CreateContext();
    ImGuiIO& io = GetIO();
    io.IniFilename = nullptr;
    io.LogFilename = nullptr;
    io.ConfigFlags |= ImGuiConfigFlags_NoMouseCursorChange * 0;

    ImFontConfig cfg;
    cfg.FontDataOwnedByAtlas = false;
    cfg.OversampleH = 3;
    cfg.OversampleV = 2;

    // Extra blocks so names can contain punctuation and symbols (‹ › « » – — • ™ ★ ♥ arrows,
    // box drawing, fullwidth forms, Greek/Cyrillic, ...). ImGui only packs glyphs the font
    // actually has, so listing a whole block costs nothing for the missing ones.
    static const ImWchar kExtraRanges[] = {
        0x0100, 0x024F, // Latin Extended-A / Latin Extended-B
        0x0370, 0x03FF, // Greek and Coptic
        0x0400, 0x04FF, // Cyrillic
        0x2000, 0x206F, // General punctuation (‹ › « » – — … •)
        0x20A0, 0x20CF, // Currency symbols
        0x2100, 0x214F, // Letterlike symbols (™, №)
        0x2150, 0x218F, // Number forms (⅓, ⅔)
        0x2190, 0x21FF, // Arrows
        0x2200, 0x22FF, // Mathematical operators
        0x2300, 0x23FF, // Miscellaneous technical
        0x2460, 0x24FF, // Enclosed alphanumerics (①, ⒈)
        0x2500, 0x257F, // Box drawing
        0x2580, 0x259F, // Block elements
        0x25A0, 0x25FF, // Geometric shapes (■, ●, ▲)
        0x2600, 0x26FF, // Miscellaneous symbols (★, ☆, ♥, ♪)
        0x2700, 0x27BF, // Dingbats (✓, ✗)
        0x2900, 0x297F, // Supplemental arrows-B
        0x2B00, 0x2BFF, // Miscellaneous symbols and arrows (⭐, ⬆)
        0x3000, 0x303F, // CJK symbols and punctuation (、。「」)
        0xFF00, 0xFFEF, // Halfwidth and fullwidth forms
        0
    };

    ImFontGlyphRangesBuilder builder;
    builder.AddRanges(io.Fonts->GetGlyphRangesDefault());
    builder.AddRanges(kExtraRanges);
    // static: ImGui keeps the pointer in its font config and may rebuild the atlas later.
    static ImVector<ImWchar> glyphRanges;
    builder.BuildRanges(&glyphRanges);

    // Lexend covers Latin and common punctuation but no stars/arrows/box drawing, so merge a
    // Windows font for the remaining blocks. Missing files are simply skipped.
    const char* fallbacks[2] = { nullptr, nullptr };
    const char* fallbackCandidates[] = {
        "C:\\Windows\\Fonts\\segoeui.ttf",     // Latin Extended, Greek, Cyrillic
        "C:\\Windows\\Fonts\\seguisym.ttf",    // arrows, stars, hearts, box drawing, dingbats
        "C:\\Windows\\Fonts\\arial.ttf",
        "C:\\Windows\\Fonts\\arialuni.ttf"
    };
    for (const char* path : fallbackCandidates)
    {
        if (GetFileAttributesA(path) == INVALID_FILE_ATTRIBUTES) continue;
        if (!fallbacks[0]) fallbacks[0] = path;
        else if (!fallbacks[1]) { fallbacks[1] = path; break; }
    }

    auto load = [&](unsigned char* data, size_t size, float px, bool extended) {
        const ImWchar* ranges = extended ? glyphRanges.Data : io.Fonts->GetGlyphRangesDefault();
        ImFont* font = io.Fonts->AddFontFromMemoryTTF(data, (int)size, px, &cfg, ranges);
        if (extended)
        {
            for (const char* path : fallbacks)
            {
                if (!path) continue;
                ImFontConfig merge;
                merge.MergeMode = true;
                merge.OversampleH = 1;
                merge.OversampleV = 1;
                io.Fonts->AddFontFromFileTTF(path, px, &merge, glyphRanges.Data);
            }
        }
        return font;
    };
    fonts::text = load(lexend_regular, sizeof(lexend_regular), 14.f, true);
    fonts::sm = load(lexend_regular, sizeof(lexend_regular), 12.5f, true);
    fonts::bold = load(lexend_bold, sizeof(lexend_bold), 13.5f, false);
    fonts::title = load(lexend_bold, sizeof(lexend_bold), 21.f, false);
    fonts::brand = load(lexend_bold, sizeof(lexend_bold), 19.f, false);
    io.FontDefault = fonts::text;
    // the customized imgui_widgets.cpp draws its inputs with these
    font::lexend_regular = fonts::sm;
    font::lexend_bold = fonts::bold;
    font::lexend_general_bold = fonts::bold;
    font::icomoon = fonts::sm;
    font::icomoon_widget = fonts::sm;
    font::icomoon_widget2 = fonts::sm;

    ImGui_ImplWin32_Init(g_hwnd);
    ImGui_ImplDX11_Init(g_dev, g_ctx);

    app::Init();

    bool done = false;
    while (!done)
    {
        MSG msg;
        while (PeekMessageW(&msg, nullptr, 0, 0, PM_REMOVE))
        {
            TranslateMessage(&msg);
            DispatchMessageW(&msg);
            if (msg.message == WM_QUIT) done = true;
        }
        if (done) break;
        if (IsIconic(g_hwnd)) { Sleep(30); continue; }

        ImGui_ImplDX11_NewFrame();
        ImGui_ImplWin32_NewFrame();
        NewFrame();

        app::Requests req = app::Frame();

        Render();
        const ImVec4 clear = ImLerp(theme::window, ImVec4(0, 0, 0, 1), 0.45f);
        const float cc[4] = { clear.x, clear.y, clear.z, 1.f };
        g_ctx->OMSetRenderTargets(1, &g_rtv, nullptr);
        g_ctx->ClearRenderTargetView(g_rtv, cc);
        ImGui_ImplDX11_RenderDrawData(GetDrawData());
        g_swap->Present(1, 0);

        if (req.close) PostMessageW(g_hwnd, WM_CLOSE, 0, 0);
        if (req.minimize) ShowWindow(g_hwnd, SW_MINIMIZE);
        if (req.drag) { ReleaseCapture(); SendMessageW(g_hwnd, WM_NCLBUTTONDOWN, HTCAPTION, 0); }
    }

    app::Shutdown();
    ImGui_ImplDX11_Shutdown();
    ImGui_ImplWin32_Shutdown();
    DestroyContext();
    CleanupRT();
    if (g_swap) g_swap->Release();
    if (g_ctx) g_ctx->Release();
    if (g_dev) g_dev->Release();
    DestroyWindow(g_hwnd);
    UnregisterClassW(wc.lpszClassName, inst);
    return 0;
}
