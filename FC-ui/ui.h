// Widget kit in the look of the targetgui menu: floating header + content cards, centered card titles with an
// accent underline, rounded fields, square toggles, a sub-tab strip. Header-only, one translation unit.
#pragma once
#include "imgui.h"
#include "imgui_internal.h"
#include "imgui_settings.h"   // font:: and c:: globals used by the customized imgui_widgets.cpp
#include <algorithm>
#include <climits>
#include <cmath>
#include <map>
#include <string>
#include <unordered_map>
#include <vector>

using namespace ImGui;

// ---------------------------------------------------------------------------------------------
// Theme
// ---------------------------------------------------------------------------------------------
namespace theme
{
    inline ImVec4 window = ImColor(11, 15, 26);
    inline ImVec4 panel = ImColor(18, 24, 38);
    inline ImVec4 border = ImColor(36, 46, 68);
    inline ImVec4 field = ImColor(26, 34, 52);
    inline ImVec4 field_hi = ImColor(37, 48, 72);
    inline ImVec4 text = ImColor(240, 243, 250);
    inline ImVec4 dim = ImColor(143, 156, 182);
    inline ImVec4 dimmer = ImColor(92, 104, 130);
    inline ImVec4 off = ImColor(54, 66, 94);
    inline ImVec4 good = ImColor(74, 214, 120);
    inline ImVec4 warn = ImColor(250, 196, 80);
    inline ImVec4 bad = ImColor(238, 84, 96);
    inline ImVec4 accent = ImColor(249, 158, 26);

    struct Preset { const char* name; ImVec4 window, panel, border, field, field_hi, dim; ImVec4 accent; };

    inline const Preset kPresets[] = {
        { "Midnight", ImColor(11, 15, 26),  ImColor(18, 24, 38),  ImColor(36, 46, 68),  ImColor(26, 34, 52),  ImColor(37, 48, 72),  ImColor(143, 156, 182), ImColor(249, 158, 26) },
        { "Onyx",     ImColor(17, 17, 18),  ImColor(22, 22, 24),  ImColor(40, 40, 46),  ImColor(28, 28, 30),  ImColor(41, 41, 45),  ImColor(125, 125, 135), ImColor(102, 97, 255) },
        { "Crimson",  ImColor(18, 10, 12),  ImColor(28, 15, 18),  ImColor(66, 34, 40),  ImColor(40, 22, 26),  ImColor(58, 32, 38),  ImColor(176, 140, 146), ImColor(238, 70, 84) },
        { "Emerald",  ImColor(8, 17, 15),   ImColor(13, 26, 23),  ImColor(30, 62, 54),  ImColor(19, 38, 33),  ImColor(28, 56, 48),  ImColor(136, 176, 164), ImColor(46, 204, 142) },
        { "Violet",   ImColor(14, 10, 24),  ImColor(22, 16, 38),  ImColor(54, 40, 92),  ImColor(32, 24, 56),  ImColor(46, 34, 80),  ImColor(160, 148, 196), ImColor(168, 104, 255) },
        { "Ice",      ImColor(8, 16, 22),   ImColor(13, 25, 34),  ImColor(30, 58, 76),  ImColor(19, 37, 50),  ImColor(28, 54, 72),  ImColor(140, 172, 192), ImColor(70, 200, 255) },
    };
    inline const int kPresetCount = (int)(sizeof(kPresets) / sizeof(kPresets[0]));

    inline void Apply(int i, bool keepAccent)
    {
        const Preset& p = kPresets[std::clamp(i, 0, kPresetCount - 1)];
        window = p.window; panel = p.panel; border = p.border; field = p.field; field_hi = p.field_hi; dim = p.dim;
        if (!keepAccent) accent = p.accent;
    }
}

namespace fonts
{
    inline ImFont* text = nullptr;
    inline ImFont* sm = nullptr;
    inline ImFont* bold = nullptr;
    inline ImFont* title = nullptr;
    inline ImFont* brand = nullptr;
}

// ---------------------------------------------------------------------------------------------
// Drawing helpers
// ---------------------------------------------------------------------------------------------
namespace ui
{
    inline ImU32 Col(const ImVec4& c, float a = 1.f) { return GetColorU32(c, a); }
    inline ImVec4 Mix(const ImVec4& a, const ImVec4& b, float t) { return ImLerp(a, b, ImClamp(t, 0.f, 1.f)); }
    inline float Dt() { return GetIO().DeltaTime; }

    inline float& Anim(ImGuiID id, int slot = 0)
    {
        static std::map<std::pair<ImGuiID, int>, float> m;
        return m[{ id, slot }];
    }

    inline void Text(ImDrawList* dl, ImFont* f, const ImVec2& p, ImU32 col, const char* s, const char* e = nullptr)
    {
        dl->AddText(f, f->FontSize, p, col, s, e);
    }
    inline ImVec2 TextSize(ImFont* f, const char* s, const char* e = nullptr) { return f->CalcTextSizeA(f->FontSize, FLT_MAX, 0.f, s, e); }

    struct Chrome
    {
        ImRect tab_strip;
        const char* crumb = nullptr;
        bool pills_drawn = false;
        std::vector<ImRect> used_panels;
    };
    inline Chrome chrome;
    inline bool animations = true;
    inline float bg_opacity = 1.f;
    inline float rounding = 8.f;

    inline void ApplyStyle()
    {
        ImGuiStyle& st = GetStyle();
        ImVec4* c = st.Colors;
        c[ImGuiCol_Text] = theme::text;
        c[ImGuiCol_TextDisabled] = theme::dimmer;
        c[ImGuiCol_WindowBg] = ImVec4(0, 0, 0, 0);
        c[ImGuiCol_ChildBg] = ImVec4(0, 0, 0, 0);
        c[ImGuiCol_PopupBg] = theme::panel;
        c[ImGuiCol_Border] = theme::border;
        c[ImGuiCol_FrameBg] = theme::field;
        c[ImGuiCol_FrameBgHovered] = theme::field_hi;
        c[ImGuiCol_FrameBgActive] = theme::field_hi;
        c[ImGuiCol_ScrollbarBg] = ImVec4(0, 0, 0, 0);
        c[ImGuiCol_ScrollbarGrab] = theme::off;
        c[ImGuiCol_ScrollbarGrabHovered] = theme::dimmer;
        c[ImGuiCol_ScrollbarGrabActive] = theme::accent;
        c[ImGuiCol_Header] = theme::field;
        c[ImGuiCol_HeaderHovered] = theme::field_hi;
        c[ImGuiCol_HeaderActive] = theme::field_hi;
        c[ImGuiCol_TextSelectedBg] = ImVec4(theme::accent.x, theme::accent.y, theme::accent.z, 0.35f);
        c[ImGuiCol_Button] = theme::field;
        c[ImGuiCol_ButtonHovered] = theme::field_hi;
        c[ImGuiCol_ButtonActive] = theme::field_hi;
        c::accent = theme::accent;
        c::background::filling = theme::window;
        c::background::stroke = theme::border;
        c::elements::stroke = theme::border;
        c::elements::background = theme::field;
        c::elements::background_widget = theme::field_hi;
        c::elements::text_active = theme::text;
        c::elements::text_hov = theme::dim;
        c::elements::text = theme::dimmer;
        c::elements::mark = ImVec4(1, 1, 1, 1);
        c::elements::rounding = 4.f;
        st.FrameRounding = 4.f;
        st.PopupRounding = 6.f;
        st.ScrollbarSize = 7.f;
        st.ScrollbarRounding = 4.f;
        st.WindowPadding = ImVec2(0, 0);
        st.FramePadding = ImVec2(9.f, 7.f);
        st.ItemSpacing = ImVec2(8.f, 6.f);
        st.WindowBorderSize = 0.f;
        st.FrameBorderSize = 0.f;
        st.PopupBorderSize = 1.f;
    }

    // ---- panels ------------------------------------------------------------------------------
    inline void PanelFrame(const ImRect& r)
    {
        ImDrawList* dl = GetWindowDrawList();
        const float rd = rounding * 0.75f;
        dl->AddRectFilled(r.Min, r.Max, Col(theme::panel, bg_opacity), rd);
        dl->AddRect(r.Min, r.Max, Col(theme::border, 0.6f), rd);
    }

    inline bool BeginPanel(const char* id, const ImRect& r, const char* title)
    {
        ImDrawList* dl = GetWindowDrawList();
        chrome.used_panels.push_back(r);
        const ImVec2 ts = TextSize(fonts::text, title);
        const ImVec2 tp(r.GetCenter().x - ts.x * 0.5f, r.Min.y + 9.f);
        Text(dl, fonts::text, tp, Col(theme::text), title);
        dl->AddRectFilled(ImVec2(tp.x - 4.f, tp.y + ts.y + 3.f), ImVec2(tp.x + ts.x + 4.f, tp.y + ts.y + 4.5f), Col(theme::accent), 1.f);

        SetCursorScreenPos(r.Min + ImVec2(16.f, 38.f));
        PushStyleVar(ImGuiStyleVar_ItemSpacing, ImVec2(8.f, 4.f));
        PushStyleVar(ImGuiStyleVar_WindowPadding, ImVec2(0, 0));
        return BeginChild(id, ImVec2(r.GetWidth() - 22.f, r.GetHeight() - 46.f), 0, ImGuiWindowFlags_NoBackground);
    }

    inline void EndPanel()
    {
        EndChild();
        PopStyleVar(2);
    }

    // ---- rows --------------------------------------------------------------------------------
    inline bool Row(const char* label, float h, ImRect& bb, ImGuiID& id)
    {
        ImGuiWindow* w = GetCurrentWindow();
        if (w->SkipItems) return false;
        id = w->GetID(label);
        const ImVec2 p = w->DC.CursorPos;
        bb = ImRect(p, p + ImVec2(GetContentRegionAvail().x - 8.f, h));
        ItemSize(bb.GetSize(), 0.f);
        return ItemAdd(bb, id);
    }

    inline const char* LabelEnd(const char* label) { return FindRenderedTextEnd(label); }

    inline void Caption(const char* text, const ImVec4& col = theme::dim)
    {
        PushStyleColor(ImGuiCol_Text, col);
        PushFont(fonts::sm);
        PushTextWrapPos(GetCursorPos().x + GetContentRegionAvail().x - 8.f);
        TextUnformatted(text);
        PopTextWrapPos();
        PopFont();
        PopStyleColor();
    }

    inline void Gap(float h = 6.f) { Dummy(ImVec2(1.f, h)); }

    inline void LabelValue(const char* label, const char* value, const ImVec4& col = theme::text)
    {
        ImRect bb; ImGuiID id;
        if (!Row(label, 24.f, bb, id)) return;
        ImDrawList* dl = GetWindowDrawList();
        Text(dl, fonts::sm, ImVec2(bb.Min.x, bb.GetCenter().y - fonts::sm->FontSize * 0.5f), Col(theme::dim), label, LabelEnd(label));
        const ImVec2 ts = TextSize(fonts::text, value);
        Text(dl, fonts::text, ImVec2(bb.Max.x - ts.x, bb.GetCenter().y - ts.y * 0.5f), Col(col), value);
    }

    inline bool Toggle(const char* label, bool* v)
    {
        ImRect bb; ImGuiID id;
        if (!Row(label, 28.f, bb, id)) return false;
        bool hovered, held;
        const bool pressed = ButtonBehavior(bb, id, &hovered, &held);
        if (pressed) *v = !*v;
        float& a = Anim(id); a = ImLerp(a, *v ? 1.f : 0.f, animations ? Dt() * 14.f : 1.f);
        float& h = Anim(id, 1); h = ImLerp(h, hovered ? 1.f : 0.f, Dt() * 12.f);
        ImDrawList* dl = GetWindowDrawList();
        Text(dl, fonts::sm, ImVec2(bb.Min.x, bb.GetCenter().y - fonts::sm->FontSize * 0.5f),
             Col(Mix(theme::dim, theme::text, ImMax(h * 0.6f, a * 0.5f))), label, LabelEnd(label));
        const ImVec2 sz(36.f, 18.f);
        const ImVec2 p0(bb.Max.x - sz.x, bb.GetCenter().y - sz.y * 0.5f);
        dl->AddRectFilled(p0, p0 + sz, Col(Mix(theme::off, theme::accent, a)), 5.f);
        const float k = 12.f, kx = p0.x + 3.f + (sz.x - k - 6.f) * a;
        dl->AddRectFilled(ImVec2(kx, p0.y + 3.f), ImVec2(kx + k, p0.y + 3.f + k), Col(Mix(theme::dim, ImVec4(1, 1, 1, 1), a)), 3.f);
        return pressed;
    }

    inline bool Button(const char* label, float width = 0.f, bool primary = false, bool danger = false, bool enabled = true)
    {
        ImGuiWindow* w = GetCurrentWindow();
        if (w->SkipItems) return false;
        const ImGuiID id = w->GetID(label);
        const ImVec2 p = w->DC.CursorPos;
        if (width <= 0.f) width = GetContentRegionAvail().x - 8.f;
        const ImRect bb(p, p + ImVec2(width, 30.f));
        ItemSize(ImVec2(width, 34.f), 0.f);
        if (!ItemAdd(bb, id)) return false;
        bool hovered = false, held = false;
        bool pressed = ButtonBehavior(bb, id, &hovered, &held);
        if (!enabled) { pressed = false; hovered = false; held = false; }
        float& hv = Anim(id, 1); hv = ImLerp(hv, held ? 1.f : hovered ? 0.7f : 0.f, Dt() * 12.f);
        const ImVec4 tint = danger ? theme::bad : theme::accent;
        ImDrawList* dl = GetWindowDrawList();
        const float alpha = enabled ? 1.f : 0.4f;
        if (primary)
        {
            const ImVec4 hi = Mix(tint, ImVec4(1, 1, 1, 1), 0.18f * hv + 0.05f);
            dl->AddRectFilledMultiColor(bb.Min, bb.Max, Col(hi, alpha), Col(hi, alpha), Col(tint, alpha), Col(tint, alpha));
            dl->AddRect(bb.Min, bb.Max, Col(Mix(tint, ImVec4(1, 1, 1, 1), 0.3f), 0.5f * alpha), 4.f);
            if (hv > 0.01f) dl->AddRect(bb.Min - ImVec2(1, 1), bb.Max + ImVec2(1, 1), Col(tint, 0.35f * hv), 5.f, 0, 2.f);
        }
        else
        {
            dl->AddRectFilled(bb.Min, bb.Max, Col(Mix(theme::field, theme::field_hi, hv), alpha), 4.f);
            if (hv > 0.01f) dl->AddRect(bb.Min, bb.Max, Col(tint, 0.6f * hv), 4.f);
        }
        const ImVec2 ts = TextSize(fonts::bold, label, LabelEnd(label));
        const ImVec4 tc = primary ? ImVec4(0.06f, 0.07f, 0.1f, 1.f) : Mix(theme::dim, danger ? theme::bad : theme::text, hv);
        Text(dl, fonts::bold, bb.GetCenter() - ts * 0.5f, Col(tc, alpha), label, LabelEnd(label));
        return pressed;
    }

    inline bool SmallButton(const char* label, float width, bool enabled = true) { return Button(label, width, false, false, enabled); }

    // Text field (the customized InputTextEx draws its own box; the label is drawn as a corner glyph, so it is a blank).
    inline bool Input(const char* id, const char* caption, char* buf, int size, float width = 0.f, ImGuiInputTextFlags flags = 0)
    {
        if (caption && *caption) Caption(caption, theme::dim);
        PushID(id);
        PushFont(fonts::sm);
        if (width <= 0.f) width = GetContentRegionAvail().x - 8.f;
        const bool r = InputTextEx(" ", "", buf, size, ImVec2(width, 36.f), flags);
        PopFont();
        PopID();
        return r;
    }

    inline bool InputMulti(const char* id, char* buf, int size, ImVec2 sz)
    {
        PushID(id);
        PushFont(fonts::sm);
        const bool r = InputTextEx(" ", "", buf, size, sz, ImGuiInputTextFlags_Multiline);
        PopFont();
        PopID();
        return r;
    }

    // Number field backed by a text buffer that follows the value while the field is not being edited.
    inline bool InputNumber(const char* id, float width, bool isDouble, int* iv, double* dv)
    {
        static std::unordered_map<ImGuiID, std::string> bufs;
        PushID(id);
        const ImGuiID wid = GetCurrentWindow()->GetID(" ");
        std::string& b = bufs[wid];
        if (GetActiveID() != wid)
        {
            char t[48];
            if (isDouble) snprintf(t, sizeof t, "%g", *dv); else snprintf(t, sizeof t, "%d", *iv);
            b = t;
        }
        char tmp[48];
        snprintf(tmp, sizeof tmp, "%s", b.c_str());
        PushFont(fonts::sm);
        const bool edited = InputTextEx(" ", "", tmp, sizeof tmp, ImVec2(width, 36.f), ImGuiInputTextFlags_CharsDecimal);
        PopFont();
        bool changed = false;
        if (edited)
        {
            b = tmp;
            if (isDouble) { *dv = atof(tmp); changed = true; }
            else { *iv = (int)std::clamp(atoll(tmp), (long long)INT_MIN, (long long)INT_MAX); changed = true; }
        }
        PopID();
        return changed;
    }

    inline bool InputInt(const char* id, int* v, float width = 90.f) { return InputNumber(id, width, false, v, nullptr); }
    inline bool InputDouble(const char* id, double* v, float width = 120.f) { return InputNumber(id, width, true, nullptr, v); }

    // Hue bar + swatches for the accent color.
    inline bool AccentPicker(ImVec4* col)
    {
        bool changed = false;
        ImGuiWindow* w = GetCurrentWindow();
        const ImVec2 p = w->DC.CursorPos;
        const float width = GetContentRegionAvail().x - 8.f;
        const ImGuiID id = w->GetID("##hue");
        const ImRect bb(p, p + ImVec2(width, 22.f));
        ItemSize(ImVec2(width, 30.f), 0.f);
        ImDrawList* dl = GetWindowDrawList();
        float h, s, v;
        ColorConvertRGBtoHSV(col->x, col->y, col->z, h, s, v);
        if (ItemAdd(bb, id))
        {
            bool hov, held;
            ButtonBehavior(bb, id, &hov, &held);
            if (held)
            {
                h = ImClamp((GetIO().MousePos.x - bb.Min.x) / width, 0.f, 0.999f);
                if (s < 0.3f) s = 0.8f;
                if (v < 0.5f) v = 1.f;
                ColorConvertHSVtoRGB(h, s, v, col->x, col->y, col->z);
                changed = true;
            }
        }
        const int seg = 24;
        for (int i = 0; i < seg; i++)
        {
            ImVec4 a, b;
            ColorConvertHSVtoRGB(i / (float)seg, 0.8f, 1.f, a.x, a.y, a.z);
            ColorConvertHSVtoRGB((i + 1) / (float)seg, 0.8f, 1.f, b.x, b.y, b.z);
            a.w = b.w = 1.f;
            dl->AddRectFilledMultiColor(ImVec2(bb.Min.x + width * i / seg, bb.Min.y), ImVec2(bb.Min.x + width * (i + 1) / seg, bb.Max.y), Col(a), Col(b), Col(b), Col(a));
        }
        dl->AddRect(bb.Min, bb.Max, Col(theme::border), 4.f);
        const float kx = bb.Min.x + width * h;
        dl->AddRectFilled(ImVec2(kx - 3.f, bb.Min.y - 3.f), ImVec2(kx + 3.f, bb.Max.y + 3.f), Col(ImVec4(1, 1, 1, 1)), 3.f);

        static const ImU32 sw[] = { IM_COL32(249, 158, 26, 255), IM_COL32(102, 97, 255, 255), IM_COL32(238, 70, 84, 255), IM_COL32(46, 204, 142, 255),
                                    IM_COL32(168, 104, 255, 255), IM_COL32(70, 200, 255, 255), IM_COL32(255, 105, 180, 255), IM_COL32(250, 220, 60, 255) };
        const float cell = (width - 7.f * 6.f) / 8.f;
        const ImVec2 sp = GetCursorScreenPos();
        for (int i = 0; i < 8; i++)
        {
            const ImRect r(sp + ImVec2(i * (cell + 6.f), 0), sp + ImVec2(i * (cell + 6.f) + cell, 26.f));
            const ImGuiID sid = w->GetID(i + 100);
            bool hov, held;
            if (ItemAdd(r, sid) && ButtonBehavior(r, sid, &hov, &held))
            {
                const ImVec4 c4 = ColorConvertU32ToFloat4(sw[i]);
                *col = ImVec4(c4.x, c4.y, c4.z, 1.f);
                changed = true;
            }
            dl->AddRectFilled(r.Min, r.Max, sw[i], 5.f);
            if (IsItemHovered()) dl->AddRect(r.Min - ImVec2(1, 1), r.Max + ImVec2(1, 1), Col(theme::text, 0.8f), 6.f, 0, 1.5f);
        }
        Dummy(ImVec2(1.f, 32.f));
        return changed;
    }

    // Row with a label, a slider track and the value on the right.
    inline bool SliderInt(const char* label, int* v, int lo, int hi)
    {
        ImRect bb; ImGuiID id;
        if (!Row(label, 38.f, bb, id)) return false;
        bool hovered, held;
        ButtonBehavior(bb, id, &hovered, &held);
        bool changed = false;
        const float tx0 = bb.Min.x, tx1 = bb.Max.x, ty = bb.Max.y - 9.f;
        if (held)
        {
            const float t = ImClamp((GetIO().MousePos.x - tx0) / (tx1 - tx0), 0.f, 1.f);
            const int nv = lo + (int)floorf(t * (float)(hi - lo) + 0.5f);
            if (nv != *v) { *v = nv; changed = true; }
        }
        const float t = hi > lo ? (float)(*v - lo) / (float)(hi - lo) : 0.f;
        float& a = Anim(id); a = ImLerp(a, t, animations ? Dt() * 18.f : 1.f);
        float& h = Anim(id, 1); h = ImLerp(h, (hovered || held) ? 1.f : 0.f, Dt() * 12.f);
        ImDrawList* dl = GetWindowDrawList();
        Text(dl, fonts::sm, ImVec2(bb.Min.x, bb.Min.y + 2.f), Col(Mix(theme::dim, theme::text, h)), label, LabelEnd(label));
        char val[24]; snprintf(val, sizeof val, "%d", *v);
        const ImVec2 vs = TextSize(fonts::sm, val);
        Text(dl, fonts::sm, ImVec2(bb.Max.x - vs.x, bb.Min.y + 2.f), Col(theme::text), val);
        dl->AddRectFilled(ImVec2(tx0, ty - 2.f), ImVec2(tx1, ty + 2.f), Col(theme::off), 2.f);
        const float fx = tx0 + (tx1 - tx0) * a;
        dl->AddRectFilled(ImVec2(tx0, ty - 2.f), ImVec2(fx, ty + 2.f), Col(theme::accent), 2.f);
        dl->AddCircleFilled(ImVec2(fx, ty), 5.f + 1.5f * h, Col(Mix(theme::text, theme::accent, 0.2f)), 20);
        return changed;
    }

    // Section tabs across the strip under the header; active one in bright text with an accent underline.
    inline bool Pills(const char* const names[], int count, int* current)
    {
        bool changed = false;
        if (count <= 0) return false;
        *current = ImClamp(*current, 0, count - 1);
        ImDrawList* dl = GetWindowDrawList();
        const ImRect& r = chrome.tab_strip;
        const float cellW = r.GetWidth() / (float)count;
        for (int i = 0; i < count; i++)
        {
            const ImVec2 cmin(r.Min.x + cellW * i, r.Min.y);
            SetCursorScreenPos(cmin);
            PushID(i);
            const bool clicked = InvisibleButton("##sect", ImVec2(cellW, r.GetHeight()));
            const bool hovered = IsItemHovered();
            const ImGuiID id = GetItemID();
            PopID();
            if (clicked && *current != i) { *current = i; changed = true; }
            float& a = Anim(id); a = ImLerp(a, *current == i ? 1.f : 0.f, animations ? Dt() * 14.f : 1.f);
            float& h = Anim(id, 1); h = ImLerp(h, hovered ? 1.f : 0.f, Dt() * 14.f);
            const ImVec2 sz = TextSize(fonts::text, names[i]);
            const ImVec2 tp(cmin.x + (cellW - sz.x) * 0.5f, r.GetCenter().y - sz.y * 0.5f - 2.f);
            Text(dl, fonts::text, tp, Col(Mix(Mix(theme::dim, theme::text, h * 0.5f), theme::text, a)), names[i]);
            if (a > 0.01f)
            {
                const float half = (sz.x * 0.5f + 6.f) * a, cx = tp.x + sz.x * 0.5f, y = tp.y + sz.y + 5.f;
                dl->AddRectFilled(ImVec2(cx - half, y), ImVec2(cx + half, y + 2.f), Col(theme::accent, a), 1.f);
            }
        }
        chrome.crumb = names[*current];
        chrome.pills_drawn = true;
        return changed;
    }

    // Two (or more) mutually exclusive choices drawn as a segmented control.
    inline bool Segment(const char* id, const char* const names[], int count, int* current, float height = 28.f)
    {
        PushID(id);
        bool changed = false;
        ImGuiWindow* w = GetCurrentWindow();
        const ImVec2 p = w->DC.CursorPos;
        const float totalW = GetContentRegionAvail().x - 8.f;
        const float cell = totalW / (float)count;
        ItemSize(ImVec2(totalW, height + 4.f), 0.f);
        ImDrawList* dl = GetWindowDrawList();
        dl->AddRectFilled(p, p + ImVec2(totalW, height), Col(theme::field), 5.f);
        for (int i = 0; i < count; i++)
        {
            const ImRect cb(p + ImVec2(cell * i, 0), p + ImVec2(cell * (i + 1), height));
            const ImGuiID cid = w->GetID(i);
            bool hovered, held;
            if (ItemAdd(cb, cid) && ButtonBehavior(cb, cid, &hovered, &held)) { *current = i; changed = true; }
            const bool hov = IsItemHovered();
            float& a = Anim(cid); a = ImLerp(a, *current == i ? 1.f : 0.f, animations ? Dt() * 14.f : 1.f);
            if (a > 0.01f)
                dl->AddRectFilled(cb.Min + ImVec2(2, 2), cb.Max - ImVec2(2, 2), Col(theme::accent, 0.9f * a), 4.f);
            const ImVec2 ts = TextSize(fonts::sm, names[i]);
            const ImVec4 tc = Mix(Mix(theme::dim, theme::text, hov ? 0.6f : 0.f), ImVec4(0.06f, 0.07f, 0.1f, 1.f), a);
            Text(dl, fonts::sm, cb.GetCenter() - ts * 0.5f, Col(tc), names[i]);
        }
        PopID();
        return changed;
    }

    inline void Chip(ImDrawList* dl, ImVec2 pos, const char* text, const ImVec4& col)
    {
        const ImVec2 ts = TextSize(fonts::sm, text);
        dl->AddRectFilled(pos, pos + ts + ImVec2(16.f, 8.f), Col(col, 0.16f), 9.f);
        dl->AddCircleFilled(pos + ImVec2(8.f, 4.f + ts.y * 0.5f), 2.5f, Col(col), 12);
        Text(dl, fonts::sm, pos + ImVec2(15.f, 4.f), Col(col), text);
    }

    // List row; with `check` a small checkbox sits at the left and toggles *check without selecting the row.
    inline bool Selectable(const char* label, bool selected, const char* right = nullptr, bool* check = nullptr)
    {
        ImRect bb; ImGuiID id;
        if (!Row(label, 28.f, bb, id)) return false;
        bool hovered, held;
        bool pressed = ButtonBehavior(bb, id, &hovered, &held);
        const float inset = check ? 34.f : 12.f;
        if (pressed && check && GetIO().MousePos.x < bb.Min.x + 30.f) { *check = !*check; pressed = false; }
        float& a = Anim(id); a = ImLerp(a, selected ? 1.f : 0.f, animations ? Dt() * 14.f : 1.f);
        float& h = Anim(id, 1); h = ImLerp(h, hovered ? 1.f : 0.f, Dt() * 14.f);
        ImDrawList* dl = GetWindowDrawList();
        dl->AddRectFilled(bb.Min, bb.Max, Col(Mix(theme::panel, theme::field_hi, ImMax(h * 0.8f, a)), 1.f), 4.f);
        if (a > 0.01f) dl->AddRectFilled(bb.Min + ImVec2(0, 5), ImVec2(bb.Min.x + 3.f, bb.Max.y - 5), Col(theme::accent, a), 2.f);
        if (check)
        {
            float& c = Anim(id, 2); c = ImLerp(c, *check ? 1.f : 0.f, animations ? Dt() * 16.f : 1.f);
            const ImVec2 p0(bb.Min.x + 11.f, bb.GetCenter().y - 7.f);
            dl->AddRectFilled(p0, p0 + ImVec2(14, 14), Col(Mix(theme::off, theme::accent, c)), 4.f);
            if (c > 0.05f)
            {
                dl->AddLine(p0 + ImVec2(3.f, 7.f), p0 + ImVec2(6.f, 10.f), Col(ImVec4(0.06f, 0.07f, 0.1f, 1.f), c), 2.f);
                dl->AddLine(p0 + ImVec2(6.f, 10.f), p0 + ImVec2(11.f, 4.f), Col(ImVec4(0.06f, 0.07f, 0.1f, 1.f), c), 2.f);
            }
        }
        Text(dl, fonts::sm, ImVec2(bb.Min.x + inset, bb.GetCenter().y - fonts::sm->FontSize * 0.5f),
             Col(Mix(theme::dim, theme::text, ImMax(a, h * 0.6f))), label, LabelEnd(label));
        if (right)
        {
            const ImVec2 ts = TextSize(fonts::sm, right);
            Text(dl, fonts::sm, ImVec2(bb.Max.x - ts.x - 10.f, bb.GetCenter().y - ts.y * 0.5f), Col(theme::dimmer), right);
        }
        return pressed;
    }

    inline void ProgressBar(float frac, float width, float height = 6.f, bool indeterminate = false)
    {
        ImGuiWindow* w = GetCurrentWindow();
        const ImVec2 p = w->DC.CursorPos;
        ItemSize(ImVec2(width, height + 2.f), 0.f);
        ImDrawList* dl = GetWindowDrawList();
        dl->AddRectFilled(p, p + ImVec2(width, height), Col(theme::off, 0.7f), height * 0.5f);
        if (indeterminate)
        {
            const float t = fmodf((float)GetTime() * 0.9f, 1.f);
            const float seg = width * 0.3f, x0 = p.x - seg + (width + seg) * t;
            dl->PushClipRect(p, p + ImVec2(width, height), true);
            dl->AddRectFilled(ImVec2(x0, p.y), ImVec2(x0 + seg, p.y + height), Col(theme::accent), height * 0.5f);
            dl->PopClipRect();
        }
        else if (frac > 0.f)
            dl->AddRectFilled(p, p + ImVec2(width * ImClamp(frac, 0.f, 1.f), height), Col(theme::accent), height * 0.5f);
    }
}
