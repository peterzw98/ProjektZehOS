// Messung B-A5 (N7-B1): Neuzeichnen der Leiste (800 x 116, Stufe P3) und eines schwebenden Menues mit Schatten.
// Laeuft auf dem Host und als statisches musl-ELF im ZehOS-Gast (TCG/KVM). Ausgabe je Teil Median und Maximum in us.
// Schrift: mit FreeType (Argument Pfad zu DejaVuSans.ttf) oder ohne als feste Ersatzglyphen gleicher Groesse
// (Glyphencache: nach dem ersten Bild zaehlt nur das Mischen, das ist fuer beide gleich).
#include "ChromeDraw.h"

#include <algorithm>
#include <cstdio>
#include <cstdlib>
#include <ctime>
#include <vector>

using namespace ZehOS::Draw;

static long long now_us()
{
    timespec t {};
    clock_gettime(CLOCK_MONOTONIC, &t);
    return t.tv_sec * 1000000LL + t.tv_nsec / 1000;
}

class SyntheticFont final : public Font {
public:
    SyntheticFont() { m_ascent = 12, m_line_height = 15; }

protected:
    void load(uint32_t cp, Glyph& g) override
    {
        g.advance = cp == ' ' ? 4 : 7 + static_cast<int>(cp % 3);
        g.left = 0, g.top = 10, g.width = g.advance - 1, g.height = 10;
        g.coverage.resize(static_cast<size_t>(g.width * g.height));
        for (size_t i = 0; i < g.coverage.size(); ++i)
            g.coverage[i] = static_cast<uint8_t>((i * 37 + cp) % 3 == 0 ? 0 : (i * 91 + cp * 13) & 255);
    }
};

static std::vector<uint32_t> u32(char const* s)
{
    std::vector<uint32_t> out;
    while (*s)
        out.push_back(static_cast<unsigned char>(*s++));
    return out;
}

static void icon(Canvas& c, int x, int y, uint32_t color)
{
    // Pfeil "Zurueck" als Vertreter der 15 Strichsymbole (16 x 16, 1,5 px).
    float shaft[] = { x + 13.f, y + 8.f, x + 3.f, y + 8.f };
    float head[] = { x + 8.f, y + 3.f, x + 3.f, y + 8.f, x + 8.f, y + 13.f };
    c.stroke_polyline(shaft, 2, 1.5f, color);
    c.stroke_polyline(head, 3, 1.5f, color);
}

static void paint_bar(Canvas& c, Font& regular, Font& bold, int frame)
{
    uint32_t const frame_c = 0x181a1f, bar = 0x2b2e35, field = 0x1d2025, text = 0xeceef1, muted = 0xa2a9b4, hover = 0x3a3e47,
                   accent = 0x6cb0ff;
    c.fill_rect({ 0, 0, 800, 40 }, frame_c);
    static auto const titles = { "ZehOS Startseite", "Ladybird Browser - Dokumentation und Hilfe", "Wikipedia, die freie Enzyklopaedie",
        "Nachrichten", "GitHub - peterzw98/ProjektZehOS", "Wetter Berlin", "Suche: freetype glyph advance" };
    int x = 4, i = 0;
    for (auto const* t : titles) {
        Rect tab { x, 4, 96, 32 };
        bool active = i == 2;
        c.fill_rounded_rect(tab, 8, active ? bar : (i == 4 ? hover : frame_c));
        c.fill_rounded_rect({ x + 8, 12, 16, 16 }, 4, 0x3b82f6 + i * 0x101010);
        uint32_t letter = static_cast<uint32_t>(t[0]);
        bold.draw(c, x + 12, 25, &letter, 1, 0xffffff);
        auto s = u32(t);
        regular.draw(c, x + 30, 25, s.data(), s.size(), active ? text : muted, 96 - 30 - 26);
        float cross1[] = { x + 74.f, 14.f, x + 82.f, 22.f }, cross2[] = { x + 82.f, 14.f, x + 74.f, 22.f };
        c.stroke_polyline(cross1, 2, 1.5f, muted);
        c.stroke_polyline(cross2, 2, 1.5f, muted);
        x += 100, ++i;
    }
    c.fill_rect({ 0, 40, 800, 44 }, bar);
    for (int k = 0; k < 3; ++k) {
        Rect b { 8 + 36 * k, 46, 32, 32 };
        if (k == 0)
            c.fill_rounded_rect(b, 6, hover);
        icon(c, b.x + 8, b.y + 8, k == 1 ? muted : text);
    }
    Rect pill { 124, 46, 627, 32 };
    c.fill_rounded_rect(pill, 16, field);
    if (frame & 1)
        c.stroke_rounded_rect_outside(pill, 16, 2, accent);
    icon(c, 136, 54, muted);
    auto host = u32("de.wikipedia.org");
    auto rest = u32("/wiki/Freie_Enzyklop%C3%A4die?action=view&section=geschichte&oldid=123456789");
    int end = regular.draw(c, 160, 67, host.data(), host.size(), text);
    regular.draw(c, end, 67, rest.data(), rest.size(), muted, 751 - 24 - end);
    c.fill_rounded_rect({ 760, 46, 32, 32 }, 6, hover);
    icon(c, 768, 54, text);
    c.fill_rect({ 0, 82, 800 * ((frame % 8) + 1) / 8, 2 }, accent);
    c.fill_rect({ 0, 84, 800, 32 }, bar);
    static auto const marks = { "Start", "Nachrichten", "Wiki", "Mail", "Kalender", "Karten", "Wetter", "Rezepte", "Mehr..." };
    x = 8;
    for (auto const* m : marks) {
        auto s = u32(m);
        int w = regular.measure(s.data(), s.size()) + 32;
        c.fill_rounded_rect({ x, 88, w, 24 }, 6, x == 8 ? hover : bar);
        c.fill_rounded_rect({ x + 6, 92, 16, 16 }, 4, 0x14a39a);
        regular.draw(c, x + 26, 104, s.data(), s.size(), text);
        x += w + 4;
    }
}

static void paint_menu(Canvas& c, Font& regular)
{
    Rect menu { 480, 88, 280, 320 };
    c.shadow(menu, 12, 8, 24, 0x000000, 128);
    c.fill_rounded_rect(menu, 12, 0x2b2e35);
    c.stroke_rounded_rect_outside(menu, 12, 1, 0xffffff, 15);
    for (int r = 0; r < 9; ++r) {
        Rect row { menu.x + 6, menu.y + 6 + r * 34, menu.w - 12, 32 };
        if (r == 3)
            c.fill_rounded_rect(row, 8, 0x3a3e47);
        c.fill_rounded_rect({ row.x + 8, row.y + 8, 16, 16 }, 4, 0x8b5cf6);
        auto s = u32("Heruntergeladene Datei mit einem langen Namen.tar.gz");
        regular.draw(c, row.x + 32, row.y + 21, s.data(), s.size(), 0xeceef1, row.w - 40);
    }
}

int main(int argc, char** argv)
{
    // Die LinuxRun-Probe des Kernels startet jedes Programm mit den festen Argumenten "a1" "b 2" (CosmosLinuxRunProbe);
    // ungueltige Rundenzahl und fehlende Schriftdatei fallen deshalb auf den Standard zurueck.
    int rounds = argc > 2 ? std::atoi(argv[2]) : 0;
    if (rounds <= 0)
        rounds = 100;
    std::vector<uint32_t> pixels(800 * 560, 0x1f2227);
    Canvas canvas(pixels.data(), 800, 560, 800);
    Font* regular;
    Font* bold;
    SyntheticFont synth_regular, synth_bold;
    regular = &synth_regular, bold = &synth_bold;
    char const* source = "ersatz";
#ifdef ZEHOS_CHROME_HAS_FREETYPE
    FreeTypeFont* ft_regular = nullptr;
    FreeTypeFont* ft_bold = nullptr;
    if (argc > 1 && argv[1][0] != '-') {
        ft_regular = new FreeTypeFont(argv[1], 13);
        ft_bold = new FreeTypeFont(argc > 3 ? argv[3] : argv[1], 13);
        if (ft_regular->ok() && ft_bold->ok())
            regular = ft_regular, bold = ft_bold, source = "freetype";
    }
#endif
    long long cold0 = now_us();
    paint_bar(canvas, *regular, *bold, 0);
    long long cold = now_us() - cold0;
    std::vector<long long> bar, menu;
    for (int i = 0; i < rounds; ++i) {
        long long t0 = now_us();
        paint_bar(canvas, *regular, *bold, i);
        long long t1 = now_us();
        paint_menu(canvas, *regular);
        long long t2 = now_us();
        bar.push_back(t1 - t0), menu.push_back(t2 - t1);
    }
    std::sort(bar.begin(), bar.end());
    std::sort(menu.begin(), menu.end());
    unsigned sum = 0;
    for (auto p : pixels)
        sum = sum * 31 + p;
    std::printf("CHROMEBENCH schrift=%s runden=%d erstes_bild_us=%lld leiste_median_us=%lld leiste_max_us=%lld "
                "menue_median_us=%lld menue_max_us=%lld summe=%08x\n",
        source, rounds, cold, bar[bar.size() / 2], bar.back(), menu[menu.size() / 2], menu.back(), sum);
    std::fflush(stdout);
    return 0;
}
