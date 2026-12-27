// Minimal JSON value / parser / writer, enough for the line protocol with the C# core.
#pragma once
#include <cstdio>
#include <cstdlib>
#include <map>
#include <string>
#include <vector>

struct Json
{
    enum Type { Null, Bool, Num, Str, Arr, Obj } type = Null;
    bool b = false;
    double n = 0;
    std::string s;
    std::vector<Json> a;
    std::map<std::string, Json> o;

    Json() {}
    Json(bool v) : type(Bool), b(v) {}
    Json(int v) : type(Num), n(v) {}
    Json(double v) : type(Num), n(v) {}
    Json(const char* v) : type(Str), s(v) {}
    Json(const std::string& v) : type(Str), s(v) {}
    static Json Object() { Json j; j.type = Obj; return j; }
    static Json Array() { Json j; j.type = Arr; return j; }

    Json& operator[](const std::string& k) { type = Obj; return o[k]; }
    const Json& get(const std::string& k) const
    {
        static const Json none;
        auto it = o.find(k);
        return it == o.end() ? none : it->second;
    }
    void push(const Json& v) { type = Arr; a.push_back(v); }

    std::string str(const char* def = "") const { return type == Str ? s : def; }
    double num(double def = 0) const { return type == Num ? n : (type == Bool ? (b ? 1 : 0) : def); }
    bool boolean(bool def = false) const { return type == Bool ? b : (type == Num ? n != 0 : def); }

    static void Escape(std::string& out, const std::string& v)
    {
        out += '"';
        for (unsigned char c : v)
        {
            switch (c)
            {
            case '"': out += "\\\""; break;
            case '\\': out += "\\\\"; break;
            case '\n': out += "\\n"; break;
            case '\r': out += "\\r"; break;
            case '\t': out += "\\t"; break;
            default:
                if (c < 0x20) { char buf[8]; snprintf(buf, sizeof buf, "\\u%04x", c); out += buf; }
                else out += (char)c;
            }
        }
        out += '"';
    }

    std::string dump() const
    {
        std::string out;
        write(out);
        return out;
    }

    void write(std::string& out) const
    {
        switch (type)
        {
        case Null: out += "null"; break;
        case Bool: out += b ? "true" : "false"; break;
        case Num: { char buf[48]; snprintf(buf, sizeof buf, "%.17g", n); out += buf; break; }
        case Str: Escape(out, s); break;
        case Arr:
            out += '[';
            for (size_t i = 0; i < a.size(); i++) { if (i) out += ','; a[i].write(out); }
            out += ']';
            break;
        case Obj:
        {
            out += '{';
            bool first = true;
            for (auto& kv : o) { if (!first) out += ','; first = false; Escape(out, kv.first); out += ':'; kv.second.write(out); }
            out += '}';
            break;
        }
        }
    }

    static bool Parse(const std::string& text, Json& out)
    {
        size_t i = 0;
        return value(text, i, out);
    }

private:
    static void ws(const std::string& t, size_t& i) { while (i < t.size() && (t[i] == ' ' || t[i] == '\t' || t[i] == '\r' || t[i] == '\n')) i++; }

    static void utf8(std::string& out, unsigned cp)
    {
        if (cp < 0x80) out += (char)cp;
        else if (cp < 0x800) { out += (char)(0xC0 | (cp >> 6)); out += (char)(0x80 | (cp & 0x3F)); }
        else { out += (char)(0xE0 | (cp >> 12)); out += (char)(0x80 | ((cp >> 6) & 0x3F)); out += (char)(0x80 | (cp & 0x3F)); }
    }

    static bool string(const std::string& t, size_t& i, std::string& out)
    {
        if (i >= t.size() || t[i] != '"') return false;
        i++;
        while (i < t.size() && t[i] != '"')
        {
            if (t[i] == '\\' && i + 1 < t.size())
            {
                char c = t[++i];
                switch (c)
                {
                case 'n': out += '\n'; break;
                case 'r': out += '\r'; break;
                case 't': out += '\t'; break;
                case 'b': out += '\b'; break;
                case 'f': out += '\f'; break;
                case 'u':
                {
                    if (i + 4 >= t.size()) return false;
                    unsigned cp = (unsigned)strtoul(t.substr(i + 1, 4).c_str(), nullptr, 16);
                    utf8(out, cp);
                    i += 4;
                    break;
                }
                default: out += c;
                }
                i++;
            }
            else out += t[i++];
        }
        if (i >= t.size()) return false;
        i++;
        return true;
    }

    static bool value(const std::string& t, size_t& i, Json& out)
    {
        ws(t, i);
        if (i >= t.size()) return false;
        char c = t[i];
        if (c == '{')
        {
            out = Object();
            i++;
            ws(t, i);
            if (i < t.size() && t[i] == '}') { i++; return true; }
            while (i < t.size())
            {
                ws(t, i);
                std::string k;
                if (!string(t, i, k)) return false;
                ws(t, i);
                if (i >= t.size() || t[i] != ':') return false;
                i++;
                Json v;
                if (!value(t, i, v)) return false;
                out.o[k] = v;
                ws(t, i);
                if (i < t.size() && t[i] == ',') { i++; continue; }
                if (i < t.size() && t[i] == '}') { i++; return true; }
                return false;
            }
            return false;
        }
        if (c == '[')
        {
            out = Array();
            i++;
            ws(t, i);
            if (i < t.size() && t[i] == ']') { i++; return true; }
            while (i < t.size())
            {
                Json v;
                if (!value(t, i, v)) return false;
                out.a.push_back(v);
                ws(t, i);
                if (i < t.size() && t[i] == ',') { i++; continue; }
                if (i < t.size() && t[i] == ']') { i++; return true; }
                return false;
            }
            return false;
        }
        if (c == '"') { out.type = Str; return string(t, i, out.s); }
        if (t.compare(i, 4, "true") == 0) { out = Json(true); i += 4; return true; }
        if (t.compare(i, 5, "false") == 0) { out = Json(false); i += 5; return true; }
        if (t.compare(i, 4, "null") == 0) { out = Json(); i += 4; return true; }
        char* end = nullptr;
        double d = strtod(t.c_str() + i, &end);
        if (end == t.c_str() + i) return false;
        out = Json(d);
        i = (size_t)(end - t.c_str());
        return true;
    }
};
