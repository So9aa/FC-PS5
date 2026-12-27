// Build tool: packs a folder into one blob (embedded in FC.exe as an RCDATA resource).
// Format: "FCP1", u32 count, then per file: u16 pathLen, path (forward slashes), u32 size, bytes.
#include <cstdint>
#include <cstdio>
#include <filesystem>
#include <fstream>
#include <iterator>
#include <string>
#include <vector>
namespace fs = std::filesystem;

int main(int argc, char** argv)
{
    if (argc < 3) { fprintf(stderr, "usage: fcpack <dir> <out>\n"); return 1; }
    const fs::path root = argv[1];
    std::vector<fs::path> files;
    for (auto& e : fs::recursive_directory_iterator(root))
        if (e.is_regular_file()) files.push_back(e.path());
    std::ofstream out(argv[2], std::ios::binary);
    out.write("FCP1", 4);
    uint32_t n = (uint32_t)files.size();
    out.write((char*)&n, 4);
    for (auto& f : files)
    {
        std::string rel = fs::relative(f, root).generic_string();
        std::ifstream in(f, std::ios::binary);
        std::vector<char> data((std::istreambuf_iterator<char>(in)), std::istreambuf_iterator<char>());
        uint16_t pl = (uint16_t)rel.size();
        uint32_t sz = (uint32_t)data.size();
        out.write((char*)&pl, 2); out.write(rel.data(), pl);
        out.write((char*)&sz, 4); out.write(data.data(), sz);
    }
    printf("packed %u files\n", n);
    return out.good() ? 0 : 1;
}
