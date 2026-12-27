#pragma once
// Custom interaction-menu banner: image -> the DDS texture GTA V draws behind the menu.
//
// GTA V has no PNG/JPG/GIF images at runtime. The interaction menu header is the sprite
// "interaction_bgd" inside the texture dictionary commonmenu.ytd, i.e. a DDS texture packed in an
// RPF, and the moving shine over it is the Scaleform movie "mp_menu_glare" (a Flash GFX, not a
// texture). This module only builds the replacement texture: WIC decodes the image (GIF: one
// frame), the result is resized to the texture size the menu uses, and written as a 32-bit BGRA
// DDS with a full mip chain plus a PNG for checking and install notes.

#include <windows.h>
#include <wincodec.h>

#include <algorithm>
#include <cmath>
#include <cstdio>
#include <cstring>
#include <string>
#include <vector>

namespace bannerpack
{
    // windows.h may already be included by the caller, so its min/max macros are live in this
    // file. These helpers keep the arithmetic readable without depending on NOMINMAX.
    template <typename T> inline T Min(T a, T b) { return a < b ? a : b; }
    template <typename T> inline T Max(T a, T b) { return a > b ? a : b; }

    struct Image
    {
        int width = 0;
        int height = 0;
        int frames = 1;                    // GIF frame count, 1 for stills
        std::vector<unsigned char> bgra;   // width * height * 4, top-down

        bool ok() const
        {
            return width > 0 && height > 0 && bgra.size() == (size_t)width * height * 4;
        }
    };

    enum Fit { Stretch = 0, Cover = 1, Contain = 2 };

    inline std::wstring Wide(const std::string& text)
    {
        if (text.empty())
            return std::wstring();
        int n = MultiByteToWideChar(CP_ACP, 0, text.c_str(), -1, nullptr, 0);
        if (n <= 1)
            return std::wstring();
        std::wstring out((size_t)n - 1, L'\0');
        MultiByteToWideChar(CP_ACP, 0, text.c_str(), -1, &out[0], n);
        return out;
    }

    template <typename T>
    struct Com
    {
        T* p = nullptr;
        Com() = default;
        Com(const Com&) = delete;
        Com& operator=(const Com&) = delete;
        ~Com() { if (p) p->Release(); }
        T* get() const { return p; }
        T** put() { return &p; }
        T* operator->() const { return p; }
    };

    inline bool EnsureCom()
    {
        static bool started = false;
        if (started)
            return true;
        HRESULT hr = CoInitializeEx(nullptr, COINIT_APARTMENTTHREADED);
        if (FAILED(hr) && hr != RPC_E_CHANGED_MODE)
            return false;
        started = true;
        return true;
    }

    inline std::string Hex(HRESULT hr)
    {
        char b[32];
        snprintf(b, sizeof b, "0x%08X", (unsigned)hr);
        return b;
    }

    // ---- DDS input ---------------------------------------------------------------------------------
    // Banner mods are shipped as DDS files, so a .dds can be used as the source as well. The top
    // mip is decoded (BC1/DXT1, BC2/DXT3, BC3/DXT5 and uncompressed 24/32-bit) into the same BGRA
    // buffer an image produces.

    inline unsigned int U32(const unsigned char* p)
    {
        return (unsigned int)p[0] | ((unsigned int)p[1] << 8) | ((unsigned int)p[2] << 16) |
               ((unsigned int)p[3] << 24);
    }

    inline unsigned short U16(const unsigned char* p)
    {
        return (unsigned short)(p[0] | (p[1] << 8));
    }

    inline bool IsDdsPath(const std::string& path)
    {
        if (path.size() < 4)
            return false;
        std::string ext = path.substr(path.size() - 4);
        for (char& c : ext)
            if (c >= 'A' && c <= 'Z')
                c = (char)(c - 'A' + 'a');
        return ext == ".dds";
    }

    inline bool ReadAll(const std::string& path, std::vector<unsigned char>& data, std::string& error)
    {
        FILE* f = fopen(path.c_str(), "rb");
        if (!f)
        {
            error = "The file could not be opened.";
            return false;
        }
        fseek(f, 0, SEEK_END);
        const long size = ftell(f);
        fseek(f, 0, SEEK_SET);
        if (size <= 0)
        {
            fclose(f);
            error = "The file is empty.";
            return false;
        }
        data.resize((size_t)size);
        const size_t got = fread(data.data(), 1, data.size(), f);
        fclose(f);
        if (got != data.size())
        {
            error = "The file could only be read partially.";
            return false;
        }
        return true;
    }

    inline void Expand565(unsigned short c, unsigned char* bgra)
    {
        // Bit replication, the same expansion the GPU and the other DDS tools use (exact match).
        const unsigned int b = c & 0x1F;
        const unsigned int g = (c >> 5) & 0x3F;
        const unsigned int r = (c >> 11) & 0x1F;
        bgra[0] = (unsigned char)((b << 3) | (b >> 2));   // B
        bgra[1] = (unsigned char)((g << 2) | (g >> 4));   // G
        bgra[2] = (unsigned char)((r << 3) | (r >> 2));   // R
        bgra[3] = 255;
    }

    // 8-byte colour block shared by BC1/BC2/BC3; threeColourMode only when c0 <= c1.
    inline void DecodeColourBlock(const unsigned char* src, unsigned char px[16][4])
    {
        const unsigned short c0 = U16(src);
        const unsigned short c1 = U16(src + 2);
        unsigned char palette[4][4];
        Expand565(c0, palette[0]);
        Expand565(c1, palette[1]);
        if (c0 > c1)
        {
            for (int i = 0; i < 3; i++)
            {
                palette[2][i] = (unsigned char)((2 * palette[0][i] + palette[1][i]) / 3);
                palette[3][i] = (unsigned char)((palette[0][i] + 2 * palette[1][i]) / 3);
            }
            palette[2][3] = palette[3][3] = 255;
        }
        else
        {
            for (int i = 0; i < 3; i++)
                palette[2][i] = (unsigned char)((palette[0][i] + palette[1][i]) / 2);
            palette[2][3] = 255;
            palette[3][0] = palette[3][1] = palette[3][2] = palette[3][3] = 0;   // transparent black
        }

        const unsigned int bits = U32(src + 4);
        for (int i = 0; i < 16; i++)
        {
            const int index = (int)((bits >> (2 * i)) & 3);
            for (int c = 0; c < 4; c++)
                px[i][c] = palette[index][c];
        }
    }

    inline void DecodeBc2Alpha(const unsigned char* src, unsigned char px[16][4])
    {
        for (int i = 0; i < 16; i++)
        {
            const int nibble = (src[i / 2] >> ((i % 2) * 4)) & 0xF;
            px[i][3] = (unsigned char)(nibble * 17);
        }
    }

    inline void DecodeBc3Alpha(const unsigned char* src, unsigned char px[16][4])
    {
        int table[8];
        table[0] = src[0];
        table[1] = src[1];
        if (table[0] > table[1])
            for (int i = 2; i < 8; i++)
                table[i] = ((8 - i) * table[0] + (i - 1) * table[1]) / 7;
        else
        {
            for (int i = 2; i < 6; i++)
                table[i] = ((6 - i) * table[0] + (i - 1) * table[1]) / 5;
            table[6] = 0;
            table[7] = 255;
        }

        unsigned long long bits = 0;
        for (int i = 0; i < 6; i++)
            bits |= (unsigned long long)src[2 + i] << (8 * i);
        for (int i = 0; i < 16; i++)
            px[i][3] = (unsigned char)table[(bits >> (3 * i)) & 7];
    }

    inline bool LoadDds(const std::string& path, Image& out, std::string& error)
    {
        std::vector<unsigned char> file;
        if (!ReadAll(path, file, error))
            return false;
        if (file.size() < 128 || memcmp(file.data(), "DDS ", 4) != 0)
        {
            error = "That file is not a DDS texture.";
            return false;
        }

        const int height = (int)U32(&file[12]);
        const int width = (int)U32(&file[16]);
        const unsigned int pfFlags = U32(&file[80]);
        const unsigned int bpp = U32(&file[88]);
        if (width < 4 || height < 4 || width > 8192 || height > 8192)
        {
            error = "The DDS size is not usable.";
            return false;
        }

        enum Kind { Bc1 = 1, Bc2 = 2, Bc3 = 3, Uncompressed = 4, RgbaOrder = 5 };
        int kind = 0;
        size_t offset = 128;

        if ((pfFlags & 0x4) != 0)   // DDPF_FOURCC
        {
            const char* cc = (const char*)&file[84];
            if (memcmp(cc, "DXT1", 4) == 0)
                kind = Bc1;
            else if (memcmp(cc, "DXT3", 4) == 0)
                kind = Bc2;
            else if (memcmp(cc, "DXT5", 4) == 0)
                kind = Bc3;
            else if (memcmp(cc, "DX10", 4) == 0)
            {
                if (file.size() < 148)
                {
                    error = "The DDS header is truncated.";
                    return false;
                }
                const unsigned int dxgi = U32(&file[128]);
                offset = 148;
                switch (dxgi)
                {
                    case 71: case 72: kind = Bc1; break;      // BC1
                    case 74: case 75: kind = Bc2; break;      // BC2
                    case 77: case 78: kind = Bc3; break;      // BC3
                    case 28: case 29: kind = RgbaOrder; break;      // R8G8B8A8
                    case 87: case 88: kind = Uncompressed; break;   // B8G8R8A8
                    default:
                        error = "This DDS compression is not supported (only BC1/BC2/BC3 and "
                                "uncompressed 32-bit). Open it in an image editor and save as PNG.";
                        return false;
                }
            }
            else
            {
                error = "This DDS compression is not supported (only DXT1/DXT3/DXT5 and "
                        "uncompressed 32-bit). Save it as PNG instead.";
                return false;
            }
        }
        else if ((pfFlags & 0x40) != 0 && (bpp == 32 || bpp == 24))   // DDPF_RGB
            kind = Uncompressed;
        else
        {
            error = "This DDS pixel format is not supported. Save the image as PNG instead.";
            return false;
        }

        out.width = width;
        out.height = height;
        out.frames = 1;
        out.bgra.assign((size_t)width * height * 4, 0);

        if (kind <= Bc3)
        {
            const int blockBytes = kind == Bc1 ? 8 : 16;
            const int blocksX = (width + 3) / 4;
            const int blocksY = (height + 3) / 4;
            if (file.size() < offset + (size_t)blocksX * blocksY * blockBytes)
            {
                error = "The DDS data is shorter than its header says.";
                return false;
            }
            for (int by = 0; by < blocksY; by++)
            {
                for (int bx = 0; bx < blocksX; bx++)
                {
                    const unsigned char* src = &file[offset + ((size_t)by * blocksX + bx) * blockBytes];
                    unsigned char px[16][4];
                    if (kind == Bc1)
                        DecodeColourBlock(src, px);
                    else
                    {
                        DecodeColourBlock(src + 8, px);
                        if (kind == Bc2)
                            DecodeBc2Alpha(src, px);
                        else
                            DecodeBc3Alpha(src, px);
                    }
                    for (int y = 0; y < 4; y++)
                        for (int x = 0; x < 4; x++)
                        {
                            const int dx = bx * 4 + x, dy = by * 4 + y;
                            if (dx >= width || dy >= height)
                                continue;
                            memcpy(&out.bgra[((size_t)dy * width + dx) * 4], px[y * 4 + x], 4);
                        }
                }
            }
            return true;
        }

        // Uncompressed: use the channel masks from the header (or the DX10 format's byte order).
        const size_t bytesPerPixel = bpp / 8;
        if (file.size() < offset + (size_t)width * height * bytesPerPixel)
        {
            error = "The DDS data is shorter than its header says.";
            return false;
        }

        unsigned int maskR = 0, maskG = 0, maskB = 0, maskA = 0;
        if (kind == RgbaOrder)
        {
            maskR = 0x000000FF; maskG = 0x0000FF00; maskB = 0x00FF0000; maskA = 0xFF000000;
        }
        else if (bytesPerPixel == 4)
        {
            maskR = U32(&file[92]); maskG = U32(&file[96]);
            maskB = U32(&file[100]); maskA = U32(&file[104]);
        }
        else
        {
            maskR = 0x00FF0000; maskG = 0x0000FF00; maskB = 0x000000FF;
        }

        auto channel = [](unsigned int value, unsigned int mask) -> unsigned char
        {
            if (mask == 0)
                return 255;
            int shift = 0, bits = 0;
            while (shift < 32 && ((mask >> shift) & 1u) == 0)
                shift++;
            unsigned int rest = mask >> shift;
            while ((rest & 1u) != 0)
            {
                bits++;
                rest >>= 1;
            }
            if (bits == 0)
                return 255;
            const unsigned int raw = (value & mask) >> shift;
            const unsigned int maxValue = (1u << bits) - 1u;
            return (unsigned char)((raw * 255u + maxValue / 2u) / maxValue);
        };

        const size_t rowBytes = (size_t)width * bytesPerPixel;
        for (int y = 0; y < height; y++)
        {
            const unsigned char* row = &file[offset + (size_t)y * rowBytes];
            for (int x = 0; x < width; x++)
            {
                unsigned int value = 0;
                for (size_t b = 0; b < bytesPerPixel; b++)
                    value |= (unsigned int)row[x * bytesPerPixel + b] << (8 * b);
                unsigned char* dst = &out.bgra[((size_t)y * width + x) * 4];
                dst[0] = channel(value, maskB);
                dst[1] = channel(value, maskG);
                dst[2] = channel(value, maskR);
                dst[3] = channel(value, maskA);
            }
        }
        return true;
    }

    // Decodes one frame (GIF: any frame, PNG/JPG/BMP: the only frame) into BGRA.
    inline bool Load(const std::string& path, int frame, Image& out, std::string& error)
    {
        out = Image();
        if (IsDdsPath(path))
            return LoadDds(path, out, error);
        if (!EnsureCom())
        {
            error = "Image decoding (COM/WIC) could not start.";
            return false;
        }

        Com<IWICImagingFactory> factory;
        HRESULT hr = CoCreateInstance(CLSID_WICImagingFactory, nullptr, CLSCTX_INPROC_SERVER,
                                      IID_PPV_ARGS(factory.put()));
        if (FAILED(hr))
        {
            error = "Windows Imaging Component is not available (" + Hex(hr) + ").";
            return false;
        }

        const std::wstring wide = Wide(path);
        Com<IWICBitmapDecoder> decoder;
        hr = factory->CreateDecoderFromFilename(wide.c_str(), nullptr, GENERIC_READ,
                                                WICDecodeMetadataCacheOnLoad, decoder.put());
        if (FAILED(hr))
        {
            error = "The image could not be opened (" + Hex(hr) + ").";
            return false;
        }

        UINT count = 1;
        decoder->GetFrameCount(&count);
        if (count == 0)
            count = 1;
        out.frames = (int)count;
        const int wanted = std::clamp(frame, 0, (int)count - 1);

        Com<IWICBitmapFrameDecode> source;
        hr = decoder->GetFrame((UINT)wanted, source.put());
        if (FAILED(hr))
        {
            error = "Frame " + std::to_string(wanted) + " could not be read (" + Hex(hr) + ").";
            return false;
        }

        Com<IWICFormatConverter> converter;
        hr = factory->CreateFormatConverter(converter.put());
        if (FAILED(hr))
        {
            error = "The image converter could not be created (" + Hex(hr) + ").";
            return false;
        }
        hr = converter->Initialize(source.get(), GUID_WICPixelFormat32bppBGRA, WICBitmapDitherTypeNone,
                                   nullptr, 0.0, WICBitmapPaletteTypeCustom);
        if (FAILED(hr))
        {
            error = "The image format is not supported (" + Hex(hr) + ").";
            return false;
        }

        UINT w = 0, h = 0;
        converter->GetSize(&w, &h);
        if (w == 0 || h == 0 || w > 8192 || h > 8192)
        {
            error = "The image size is not usable (it must be 8192 px or less each way).";
            return false;
        }

        out.width = (int)w;
        out.height = (int)h;
        out.bgra.resize((size_t)w * h * 4);
        hr = converter->CopyPixels(nullptr, w * 4, (UINT)out.bgra.size(), out.bgra.data());
        if (FAILED(hr))
        {
            error = "The image pixels could not be read (" + Hex(hr) + ").";
            out = Image();
            return false;
        }
        return true;
    }

    inline void Sample(const Image& img, double sx, double sy, unsigned char* dst)
    {
        const int x0 = (int)std::floor(sx);
        const int y0 = (int)std::floor(sy);
        const double tx = sx - x0;
        const double ty = sy - y0;
        const int xa = std::clamp(x0, 0, img.width - 1);
        const int xb = std::clamp(x0 + 1, 0, img.width - 1);
        const int ya = std::clamp(y0, 0, img.height - 1);
        const int yb = std::clamp(y0 + 1, 0, img.height - 1);

        const unsigned char* p00 = &img.bgra[((size_t)ya * img.width + xa) * 4];
        const unsigned char* p10 = &img.bgra[((size_t)ya * img.width + xb) * 4];
        const unsigned char* p01 = &img.bgra[((size_t)yb * img.width + xa) * 4];
        const unsigned char* p11 = &img.bgra[((size_t)yb * img.width + xb) * 4];

        for (int c = 0; c < 4; c++)
        {
            const double top = p00[c] * (1.0 - tx) + p10[c] * tx;
            const double bottom = p01[c] * (1.0 - tx) + p11[c] * tx;
            dst[c] = (unsigned char)std::lround(top * (1.0 - ty) + bottom * ty);
        }
    }

    // Resizes the loaded image into a width x height BGRA buffer with the requested fit mode.
    inline bool Compose(const Image& src, int width, int height, int fit, std::vector<unsigned char>& out)
    {
        if (!src.ok() || width < 4 || height < 4 || width > 4096 || height > 4096)
            return false;

        out.assign((size_t)width * height * 4, 0);

        double scale = 1.0;
        if (fit == Stretch)
        {
            // Per-axis mapping, no letterboxing.
        }
        else if (fit == Cover)
            scale = Max((double)width / src.width, (double)height / src.height);
        else
            scale = Min((double)width / src.width, (double)height / src.height);

        const double drawW = fit == Stretch ? width : src.width * scale;
        const double drawH = fit == Stretch ? height : src.height * scale;
        const double offX = (width - drawW) * 0.5;
        const double offY = (height - drawH) * 0.5;

        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                unsigned char* dst = &out[((size_t)y * width + x) * 4];

                double sx, sy;
                if (fit == Stretch)
                {
                    sx = ((x + 0.5) / width) * src.width - 0.5;
                    sy = ((y + 0.5) / height) * src.height - 0.5;
                }
                else
                {
                    const double lx = x + 0.5 - offX;
                    const double ly = y + 0.5 - offY;
                    if (lx < 0.0 || ly < 0.0 || lx >= drawW || ly >= drawH)
                        continue;                       // Contain keeps the padding transparent
                    sx = lx / scale - 0.5;
                    sy = ly / scale - 0.5;
                }

                Sample(src, sx, sy, dst);
            }
        }
        return true;
    }

    inline void Put32(std::vector<unsigned char>& v, unsigned int x)
    {
        v.push_back((unsigned char)(x & 0xFF));
        v.push_back((unsigned char)((x >> 8) & 0xFF));
        v.push_back((unsigned char)((x >> 16) & 0xFF));
        v.push_back((unsigned char)((x >> 24) & 0xFF));
    }

    // Builds the mip chain with a plain 2x2 box filter (alpha averaged like the colour channels).
    inline std::vector<std::vector<unsigned char>> Mips(int width, int height, const std::vector<unsigned char>& base)
    {
        std::vector<std::vector<unsigned char>> levels;
        levels.push_back(base);
        int w = width, h = height;
        while (w > 1 || h > 1)
        {
            const int nw = Max(1, w / 2);
            const int nh = Max(1, h / 2);
            const std::vector<unsigned char>& prev = levels.back();
            std::vector<unsigned char> next((size_t)nw * nh * 4);
            for (int y = 0; y < nh; y++)
            {
                for (int x = 0; x < nw; x++)
                {
                    const int x0 = Min(x * 2, w - 1);
                    const int x1 = Min(x * 2 + 1, w - 1);
                    const int y0 = Min(y * 2, h - 1);
                    const int y1 = Min(y * 2 + 1, h - 1);
                    for (int c = 0; c < 4; c++)
                    {
                        unsigned s = 0;
                        s += prev[((size_t)y0 * w + x0) * 4 + c];
                        s += prev[((size_t)y0 * w + x1) * 4 + c];
                        s += prev[((size_t)y1 * w + x0) * 4 + c];
                        s += prev[((size_t)y1 * w + x1) * 4 + c];
                        next[((size_t)y * nw + x) * 4 + c] = (unsigned char)((s + 2) / 4);
                    }
                }
            }
            levels.push_back(std::move(next));
            w = nw;
            h = nh;
        }
        return levels;
    }

    // Uncompressed A8R8G8B8 DDS with a full mip chain, which OpenIV/CodeWalker import directly.
    inline bool WriteDds(const std::string& path, int width, int height, const std::vector<unsigned char>& bgra,
                         std::string& error)
    {
        if (width < 4 || height < 4 || bgra.size() != (size_t)width * height * 4)
        {
            error = "The image buffer does not match the size.";
            return false;
        }

        const std::vector<std::vector<unsigned char>> levels = Mips(width, height, bgra);

        std::vector<unsigned char> file;
        file.reserve(128 + bgra.size() * 2);
        const char magic[4] = { 'D', 'D', 'S', ' ' };
        file.insert(file.end(), magic, magic + 4);

        const unsigned int headerFlags = 0x1 | 0x2 | 0x4 | 0x8 | 0x1000 | 0x20000; // caps, height, width, pitch, pf, mipcount
        Put32(file, 124);                       // dwSize
        Put32(file, headerFlags);
        Put32(file, (unsigned)height);
        Put32(file, (unsigned)width);
        Put32(file, (unsigned)(width * 4));     // pitch of the top level
        Put32(file, 0);                         // depth
        Put32(file, (unsigned)levels.size());   // mip count
        for (int i = 0; i < 11; i++)
            Put32(file, 0);                     // reserved

        Put32(file, 32);                        // pixel format size
        Put32(file, 0x1 | 0x40);                // DDPF_ALPHAPIXELS | DDPF_RGB
        Put32(file, 0);                         // no fourCC
        Put32(file, 32);                        // bits per pixel
        Put32(file, 0x00FF0000);                // red mask
        Put32(file, 0x0000FF00);                // green mask
        Put32(file, 0x000000FF);                // blue mask
        Put32(file, 0xFF000000);                // alpha mask

        Put32(file, 0x1000 | (levels.size() > 1 ? 0x8 | 0x400000 : 0)); // texture | complex | mipmap
        Put32(file, 0);                         // caps2
        Put32(file, 0);                         // caps3
        Put32(file, 0);                         // caps4
        Put32(file, 0);                         // reserved2

        for (const std::vector<unsigned char>& level : levels)
            file.insert(file.end(), level.begin(), level.end());

        FILE* f = fopen(path.c_str(), "wb");
        if (!f)
        {
            error = "Could not write the DDS file.";
            return false;
        }
        const size_t written = fwrite(file.data(), 1, file.size(), f);
        fclose(f);
        if (written != file.size())
        {
            error = "The DDS file was only partially written.";
            return false;
        }
        return true;
    }

    // ---- DXT5 (BC3) output -------------------------------------------------------------------------
    // The menu banners are 512x512 DXT5 files of exactly 262,272 bytes that the menu itself reads from
    // its header folder, so the exporter can write that same format ready to replace.

    inline unsigned short Pack565(int r, int g, int b)
    {
        return (unsigned short)(((r >> 3) << 11) | ((g >> 2) << 5) | (b >> 3));
    }

    inline void Unpack565(unsigned short c, int& r, int& g, int& b)
    {
        const int b5 = c & 0x1F;
        const int g6 = (c >> 5) & 0x3F;
        const int r5 = (c >> 11) & 0x1F;
        b = (b5 << 3) | (b5 >> 2);
        g = (g6 << 2) | (g6 >> 4);
        r = (r5 << 3) | (r5 >> 2);
    }

    inline void EncodeBc3Block(const unsigned char px[16][4], unsigned char out[16])
    {
        // Alpha: min/max endpoints, 8-value interpolation (a0 > a1 keeps all values opaque-capable).
        int lo = 255, hi = 0;
        for (int i = 0; i < 16; i++)
        {
            lo = Min(lo, (int)px[i][3]);
            hi = Max(hi, (int)px[i][3]);
        }
        out[0] = (unsigned char)hi;
        out[1] = (unsigned char)lo;

        int alpha[8];
        alpha[0] = hi;
        alpha[1] = lo;
        if (hi > lo)
        {
            for (int i = 2; i < 8; i++)
                alpha[i] = ((8 - i) * hi + (i - 1) * lo + 3) / 7;
        }
        else
        {
            alpha[2] = alpha[3] = alpha[4] = alpha[5] = lo;
            alpha[6] = 0;
            alpha[7] = 255;
        }

        unsigned long long alphaBits = 0;
        for (int i = 0; i < 16; i++)
        {
            int best = 0, bestError = 1 << 30;
            for (int v = 0; v < 8; v++)
            {
                const int d = (int)px[i][3] - alpha[v];
                const int e = d < 0 ? -d : d;
                if (e < bestError)
                {
                    bestError = e;
                    best = v;
                }
            }
            alphaBits |= (unsigned long long)best << (3 * i);
        }
        for (int i = 0; i < 6; i++)
            out[2 + i] = (unsigned char)((alphaBits >> (8 * i)) & 0xFF);

        // Colour: endpoints from the per-channel range, always in the four-colour mode (c0 > c1).
        int minR = 255, minG = 255, minB = 255, maxR = 0, maxG = 0, maxB = 0;
        for (int i = 0; i < 16; i++)
        {
            minR = Min(minR, (int)px[i][2]);
            minG = Min(minG, (int)px[i][1]);
            minB = Min(minB, (int)px[i][0]);
            maxR = Max(maxR, (int)px[i][2]);
            maxG = Max(maxG, (int)px[i][1]);
            maxB = Max(maxB, (int)px[i][0]);
        }

        unsigned short c0 = Pack565(maxR, maxG, maxB);
        unsigned short c1 = Pack565(minR, minG, minB);
        if (c0 < c1)
        {
            const unsigned short t = c0;
            c0 = c1;
            c1 = t;
        }
        else if (c0 == c1)
        {
            // Flat block: c0 == c1 would switch the decoder to three-colour mode; nudge one endpoint.
            if (c0 > 0)
                c1 = (unsigned short)(c0 - 1);
            else
                c0 = 1;
        }

        int palette[4][3];
        Unpack565(c0, palette[0][0], palette[0][1], palette[0][2]);
        Unpack565(c1, palette[1][0], palette[1][1], palette[1][2]);
        for (int c = 0; c < 3; c++)
        {
            palette[2][c] = (2 * palette[0][c] + palette[1][c] + 1) / 3;
            palette[3][c] = (palette[0][c] + 2 * palette[1][c] + 1) / 3;
        }

        unsigned int colourBits = 0;
        for (int i = 0; i < 16; i++)
        {
            int best = 0, bestError = 1 << 30;
            for (int p = 0; p < 4; p++)
            {
                const int dr = (int)px[i][2] - palette[p][0];
                const int dg = (int)px[i][1] - palette[p][1];
                const int db = (int)px[i][0] - palette[p][2];
                const int e = dr * dr + dg * dg + db * db;
                if (e < bestError)
                {
                    bestError = e;
                    best = p;
                }
            }
            colourBits |= (unsigned int)best << (2 * i);
        }

        out[8] = (unsigned char)(c0 & 0xFF);
        out[9] = (unsigned char)(c0 >> 8);
        out[10] = (unsigned char)(c1 & 0xFF);
        out[11] = (unsigned char)(c1 >> 8);
        out[12] = (unsigned char)(colourBits & 0xFF);
        out[13] = (unsigned char)((colourBits >> 8) & 0xFF);
        out[14] = (unsigned char)((colourBits >> 16) & 0xFF);
        out[15] = (unsigned char)((colourBits >> 24) & 0xFF);
    }

    // 512x512 DXT5, no mips: the layout of the banner files the menu loads (262,272 bytes).
    inline bool WriteDdsDxt5(const std::string& path, int width, int height,
                             const std::vector<unsigned char>& bgra, std::string& error)
    {
        if (width < 4 || height < 4 || width % 4 != 0 || height % 4 != 0 ||
            bgra.size() != (size_t)width * height * 4)
        {
            error = "A DXT5 texture needs a size that is a multiple of 4 and matching pixels.";
            return false;
        }

        std::vector<unsigned char> file;
        file.reserve(128 + (size_t)width * height);
        const char magic[4] = { 'D', 'D', 'S', ' ' };
        file.insert(file.end(), magic, magic + 4);
        Put32(file, 124);
        Put32(file, 0x1007);                    // caps | height | width | pixel format
        Put32(file, (unsigned)height);
        Put32(file, (unsigned)width);
        Put32(file, 0);                         // pitch
        Put32(file, 0);                         // depth
        Put32(file, 0);                         // no mipmaps, like the original banner file
        for (int i = 0; i < 11; i++)
            Put32(file, 0);
        Put32(file, 32);                        // pixel format size
        Put32(file, 0x4);                       // DDPF_FOURCC
        const char fourCC[4] = { 'D', 'X', 'T', '5' };
        file.insert(file.end(), fourCC, fourCC + 4);
        Put32(file, 0);                         // bits per pixel
        Put32(file, 0);                         // red mask
        Put32(file, 0);                         // green mask
        Put32(file, 0);                         // blue mask
        Put32(file, 0);                         // alpha mask
        Put32(file, 0x1000);                    // caps: texture
        Put32(file, 0);
        Put32(file, 0);
        Put32(file, 0);
        Put32(file, 0);

        for (int by = 0; by < height; by += 4)
        {
            for (int bx = 0; bx < width; bx += 4)
            {
                unsigned char px[16][4];
                for (int y = 0; y < 4; y++)
                    for (int x = 0; x < 4; x++)
                        memcpy(px[y * 4 + x], &bgra[((size_t)(by + y) * width + (bx + x)) * 4], 4);
                unsigned char block[16];
                EncodeBc3Block(px, block);
                file.insert(file.end(), block, block + 16);
            }
        }

        FILE* f = fopen(path.c_str(), "wb");
        if (!f)
        {
            error = "Could not write the DDS file.";
            return false;
        }
        const size_t written = fwrite(file.data(), 1, file.size(), f);
        fclose(f);
        if (written != file.size())
        {
            error = "The DDS file was only partially written.";
            return false;
        }
        return true;
    }

    // ---- BC1 (DXT1) and the block order the console header texture uses ----------------------------
    // The header inside the running PS4 build is a 512x128 BC1 sprite, and its pixels are not stored in
    // reading order: the GPU reads them in a swizzled order. Measured on 1.57 by writing a bit coded
    // pattern into the live sprite and reading the bits back off the screen: the picture's 4x4 block at
    // (bx, by) sits at the buffer slot whose bits are
    //   bit0 bx0, bit1 by0, bit2 bx1, bit3 by1, bit4 bx2, bit5 by2,
    //   bit6 bx3, bit7 bx4, bit8 bx5, bit9 bx6, bit10 by3, bit11 by4
    // for a 128x32 block (512x128 pixel) sprite. "Linear" is kept for anything that reads plain rows.

    inline void EncodeBc1Block(const unsigned char px[16][4], unsigned char out[8])
    {
        int minR = 255, minG = 255, minB = 255, maxR = 0, maxG = 0, maxB = 0;
        for (int i = 0; i < 16; i++)
        {
            minR = Min(minR, (int)px[i][2]);
            minG = Min(minG, (int)px[i][1]);
            minB = Min(minB, (int)px[i][0]);
            maxR = Max(maxR, (int)px[i][2]);
            maxG = Max(maxG, (int)px[i][1]);
            maxB = Max(maxB, (int)px[i][0]);
        }

        unsigned short c0 = Pack565(maxR, maxG, maxB);
        unsigned short c1 = Pack565(minR, minG, minB);
        if (c0 < c1)
        {
            const unsigned short t = c0;
            c0 = c1;
            c1 = t;
        }
        else if (c0 == c1)
        {
            if (c0 > 0)
                c1 = (unsigned short)(c0 - 1);
            else
                c0 = 1;
        }

        int palette[4][3];
        Unpack565(c0, palette[0][0], palette[0][1], palette[0][2]);
        Unpack565(c1, palette[1][0], palette[1][1], palette[1][2]);
        for (int c = 0; c < 3; c++)
        {
            palette[2][c] = (2 * palette[0][c] + palette[1][c] + 1) / 3;
            palette[3][c] = (palette[0][c] + 2 * palette[1][c] + 1) / 3;
        }

        unsigned int colourBits = 0;
        for (int i = 0; i < 16; i++)
        {
            int best = 0, bestError = 1 << 30;
            for (int p = 0; p < 4; p++)
            {
                const int dr = (int)px[i][2] - palette[p][0];
                const int dg = (int)px[i][1] - palette[p][1];
                const int db = (int)px[i][0] - palette[p][2];
                const int e = dr * dr + dg * dg + db * db;
                if (e < bestError)
                {
                    bestError = e;
                    best = p;
                }
            }
            colourBits |= (unsigned int)best << (2 * i);
        }

        out[0] = (unsigned char)(c0 & 0xFF);
        out[1] = (unsigned char)(c0 >> 8);
        out[2] = (unsigned char)(c1 & 0xFF);
        out[3] = (unsigned char)(c1 >> 8);
        out[4] = (unsigned char)(colourBits & 0xFF);
        out[5] = (unsigned char)((colourBits >> 8) & 0xFF);
        out[6] = (unsigned char)((colourBits >> 16) & 0xFF);
        out[7] = (unsigned char)((colourBits >> 24) & 0xFF);
    }

    inline int BannerLayoutCount() { return 2; }

    inline const char* BannerLayoutName(int layout)
    {
        switch (layout)
        {
            case 1: return "Linear";
            default: return "PS5 tiled (1.57)";
        }
    }

    inline const char* BannerLayoutHint(int layout)
    {
        switch (layout)
        {
            case 1: return "Blocks in plain reading order. Only for a file that is not read by the console GPU.";
            default: return "The console's own block order for the 512x128 header, measured on this build. Use this one.";
        }
    }

    // Where one 4x4 block of the picture goes inside the texture buffer.
    inline bool BannerBlockSlot(int layout, int blocksX, int blocksY, int bx, int by, int& slot)
    {
        if (bx < 0 || by < 0 || bx >= blocksX || by >= blocksY)
            return false;

        if (layout == 1)
        {
            slot = by * blocksX + bx;
            return true;
        }

        // The tiled order was measured for the 512x128 header sprite; it has no meaning elsewhere.
        if (blocksX != 128 || blocksY != 32)
            return false;

        int v = (bx & 1) | ((by & 1) << 1) | (((bx >> 1) & 1) << 2) | (((by >> 1) & 1) << 3);
        v |= (((bx >> 2) & 1) << 4) | (((by >> 2) & 1) << 5);
        v |= (((bx >> 3) & 1) << 6) | (((bx >> 4) & 1) << 7);
        v |= (((bx >> 5) & 1) << 8) | (((bx >> 6) & 1) << 9);
        v |= (((by >> 3) & 1) << 10) | (((by >> 4) & 1) << 11);
        slot = v;
        return true;
    }

    // Raw BC1 in the chosen block order, exactly as it has to sit in the console texture buffer.
    inline bool WriteRawBc1(const std::string& path, int width, int height,
                            const std::vector<unsigned char>& bgra, int layout, std::string& error)
    {
        if (width < 4 || height < 4 || width % 4 != 0 || height % 4 != 0 ||
            bgra.size() != (size_t)width * height * 4)
        {
            error = "A BC1 texture needs a size that is a multiple of 4 and matching pixels.";
            return false;
        }

        const int blocksX = width / 4;
        const int blocksY = height / 4;
        std::vector<unsigned char> out((size_t)blocksX * blocksY * 8, 0);

        for (int by = 0; by < blocksY; by++)
        {
            for (int bx = 0; bx < blocksX; bx++)
            {
                int slot = 0;
                if (!BannerBlockSlot(layout, blocksX, blocksY, bx, by, slot))
                {
                    error = "That layout does not fit this texture size.";
                    return false;
                }

                unsigned char px[16][4];
                for (int y = 0; y < 4; y++)
                    for (int x = 0; x < 4; x++)
                        memcpy(px[y * 4 + x], &bgra[((size_t)(by * 4 + y) * width + (bx * 4 + x)) * 4], 4);

                unsigned char block[8];
                EncodeBc1Block(px, block);
                memcpy(&out[(size_t)slot * 8], block, 8);
            }
        }

        FILE* f = fopen(path.c_str(), "wb");
        if (!f)
        {
            error = "Could not write the banner data file.";
            return false;
        }
        const size_t written = fwrite(out.data(), 1, out.size(), f);
        fclose(f);
        if (written != out.size())
        {
            error = "The banner data file was only partially written.";
            return false;
        }
        return true;
    }

    inline bool WritePng(const std::string& path, int width, int height, const std::vector<unsigned char>& bgra,
                         std::string& error)
    {
        if (!EnsureCom())
        {
            error = "COM could not start.";
            return false;
        }
        Com<IWICImagingFactory> factory;
        HRESULT hr = CoCreateInstance(CLSID_WICImagingFactory, nullptr, CLSCTX_INPROC_SERVER,
                                      IID_PPV_ARGS(factory.put()));
        if (FAILED(hr))
        {
            error = "WIC is not available.";
            return false;
        }

        Com<IWICStream> stream;
        hr = factory->CreateStream(stream.put());
        if (FAILED(hr))
        {
            error = "The PNG stream could not be created.";
            return false;
        }
        const std::wstring wide = Wide(path);
        hr = stream->InitializeFromFilename(wide.c_str(), GENERIC_WRITE);
        if (FAILED(hr))
        {
            error = "The PNG file could not be created.";
            return false;
        }

        Com<IWICBitmapEncoder> encoder;
        hr = factory->CreateEncoder(GUID_ContainerFormatPng, nullptr, encoder.put());
        if (FAILED(hr))
        {
            error = "The PNG encoder is not available.";
            return false;
        }
        hr = encoder->Initialize(stream.get(), WICBitmapEncoderNoCache);
        if (FAILED(hr))
        {
            error = "The PNG encoder could not start.";
            return false;
        }

        Com<IWICBitmapFrameEncode> frame;
        Com<IPropertyBag2> props;
        hr = encoder->CreateNewFrame(frame.put(), props.put());
        if (FAILED(hr))
        {
            error = "The PNG frame could not be created.";
            return false;
        }
        frame->Initialize(props.get());
        frame->SetSize((UINT)width, (UINT)height);
        WICPixelFormatGUID format = GUID_WICPixelFormat32bppBGRA;
        frame->SetPixelFormat(&format);
        const UINT stride = (UINT)width * 4;
        hr = frame->WritePixels((UINT)height, stride, (UINT)bgra.size(), const_cast<BYTE*>(bgra.data()));
        if (FAILED(hr))
        {
            error = "The PNG pixels could not be written.";
            return false;
        }
        frame->Commit();
        encoder->Commit();
        return true;
    }

    inline const char* FitName(int fit)
    {
        return fit == Cover ? "Cover (crop)" : fit == Contain ? "Contain (transparent padding)" : "Stretch";
    }

    // Notes for the 512x512 DXT5 header file that the interaction menu itself reads.
    inline std::string MenuHeaderNotes(const std::string& source, int frame, int frames, int fit)
    {
        std::string s;
        s += "Custom interaction-menu banner (menu header file)\r\n";
        s += "=================================================\r\n\r\n";
        s += "Source image : " + source + "\r\n";
        s += "Frame        : " + std::to_string(frame + 1) + " of " + std::to_string(frames) + "\r\n";
        s += "Format       : 512 x 512 DXT5 (BC3), no mipmaps, 262,272 bytes\r\n";
        s += "Fit          : " + std::string(FitName(fit)) + "\r\n\r\n";

        s += "WHAT THIS FILE IS\r\n";
        s += "  This menu draws its header picture from a DDS file in its own folder\r\n";
        s += "  (header\\background.dds next to the menu payload), not from commonmenu.ytd.\r\n";
        s += "  The original file there is 512x512 DXT5 of exactly 262,272 bytes, which is what\r\n";
        s += "  background.dds in this folder is.\r\n\r\n";

        s += "INSTALL\r\n";
        s += "  1. Keep a copy of the current header\\background.dds.\r\n";
        s += "  2. Replace it with background.dds from here, keeping the name.\r\n";
        s += "  3. Restart the menu (or the game) so it loads the new picture.\r\n";
        s += "  No RPF, YTD or commonmenu.ytd edit is involved.\r\n\r\n";

        s += "IF THE PICTURE LOOKS STRETCHED\r\n";
        s += "  The header is a wide strip and the menu draws this square texture into it. If the\r\n";
        s += "  result is flattened, pre-squash the picture to the strip's shape before exporting\r\n";
        s += "  (the artwork in banner packs is authored that way).\r\n";
        return s;
    }

    inline std::string InstallNotes(const std::string& source, int frame, int frames, int width, int height, int fit)
    {
        std::string s;
        s += "Custom interaction-menu banner\r\n";
        s += "==============================\r\n\r\n";
        s += "Source image : " + source + "\r\n";
        s += "Frame        : " + std::to_string(frame + 1) + " of " + std::to_string(frames) + "\r\n";
        s += "Texture size : " + std::to_string(width) + " x " + std::to_string(height) + "\r\n";
        s += "Fit          : " + std::string(FitName(fit)) + "\r\n\r\n";

        s += "FILES\r\n";
        s += "  interaction_bgd.dds  the texture to import (32-bit BGRA, full mip chain)\r\n";
        s += "  interaction_bgd.png  the same image as PNG, for checking\r\n\r\n";

        s += "WHAT IS REPLACED\r\n";
        s += "  commonmenu.ytd  ->  texture  interaction_bgd\r\n";
        s += "  That sprite is the banner the GTA Online interaction menu draws above the\r\n";
        s += "  option list. The moving shine over it is the Scaleform movie mp_menu_glare\r\n";
        s += "  (a Flash GFX movie), not a texture, so this image does not replace it.\r\n\r\n";

        s += "INSTALL (PC, OpenIV)\r\n";
        s += "  1. OpenIV -> Edit mode.\r\n";
        s += "  2. Find commonmenu.ytd (usually update\\update.rpf\\x64\\patch\\data\\cdimages\\\r\n";
        s += "     scaleform_platform_pc.rpf; older builds keep it in x64a.rpf).\r\n";
        s += "  3. Open it, select interaction_bgd and press Replace, then pick this DDS.\r\n";
        s += "     Keep the size the original texture shows; if it is 512x128 this file matches.\r\n";
        s += "  4. Save and copy the modified commonmenu.ytd into your mods folder.\r\n\r\n";

        s += "INSTALL (PS5)\r\n";
        s += "  The texture is packed inside the game's RPF and Arise writes game memory, not the\r\n";
        s += "  install, so the edited banner has to be packed back into the dictionary and\r\n";
        s += "  installed like any other GTA V asset mod on the console, then the game is\r\n";
        s += "  restarted for the menu to pick it up.\r\n\r\n";

        s += "NOTES\r\n";
        s += "  - A GIF is exported as one frame: GTA V cannot animate a texture. Animated menu\r\n";
        s += "    backgrounds are Scaleform GFX or Bink (.bik) movies.\r\n";
        s += "  - 512x128 is the usual 4:1 banner. If OpenIV shows another size, export again\r\n";
        s += "    with that size so the sprite keeps its layout.\r\n";
        return s;
    }
}
