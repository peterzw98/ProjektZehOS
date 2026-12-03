// Hosttest fuer UI/ZehOS/ChromeDraw.h (N7-B1): Pixelvergleich einzelner Formen.
// Bau und Lauf: pkgs/ladybird/tests/chrome-draw/run-host.sh (zieht den Header aus ui-zehos-5-leiste.patch).
#include "ChromeDraw.h"

#include <cstdio>
#include <cstdlib>
#include <vector>

using namespace ZehOS::Draw;

static int failures = 0;
#define CHECK(cond)                                                              \
    do {                                                                         \
        if (!(cond)) {                                                           \
            std::fprintf(stderr, "FEHLER %s:%d: %s\n", __FILE__, __LINE__, #cond); \
            ++failures;                                                          \
        }                                                                        \
    } while (0)

static constexpr uint32_t bg = 0x00102030, fg = 0x00f0e0d0, guard = 0xdeadbeef;

// Puffer mit Schutzrand: Canvas sieht nur das Innere, der Rand muss unberuehrt bleiben.
struct Buffer {
    int w, h, stride;
    std::vector<uint32_t> px;
    Buffer(int w_, int h_) : w(w_), h(h_), stride(w_ + 8), px((h_ + 8) * (w_ + 8), guard)
    {
        for (int y = 0; y < h; ++y)
            for (int x = 0; x < w; ++x)
                at(x, y) = bg;
    }
    uint32_t& at(int x, int y) { return px[(y + 4) * stride + x + 4]; }
    Canvas canvas() { return Canvas(&at(0, 0), w, h, stride); }
    bool guard_intact()
    {
        for (int y = -4; y < h + 4; ++y)
            for (int x = -4; x < w + 4; ++x)
                if ((x < 0 || y < 0 || x >= w || y >= h) && at(x, y) != guard)
                    return false;
        return true;
    }
    unsigned alpha_of(int x, int y) // Anteil von fg im Rotkanal, 0..255
    {
        int r = (at(x, y) >> 16) & 255;
        return static_cast<unsigned>((r - 0x10) * 255 / (0xf0 - 0x10));
    }
};

static bool near(unsigned a, unsigned b) { return a + 1 >= b && a <= b + 1; }

static void test_blend()
{
    CHECK(blend(bg, fg, 255) == fg);
    CHECK(blend(bg, fg, 0) == bg);
    CHECK(blend(0x00000000, 0x00ffffff, 128) == 0x00808080);
    CHECK(blend(0xff000000, 0x00ffffff, 0) == 0); // oberes Byte wird nie uebernommen
}

static void test_rounded_rect()
{
    Buffer b(40, 40);
    auto c = b.canvas();
    c.fill_rounded_rect({ 4, 4, 32, 32 }, 6, fg);
    CHECK(b.at(4, 4) == bg);          // aeusserste Ecke bleibt frei
    CHECK(b.at(20, 20) == fg);        // Innen voll
    CHECK(b.at(10, 4) == fg);         // gerade Oberkante ab x = 4 + 6
    CHECK(b.at(4, 10) == fg);
    CHECK(b.at(3, 20) == bg && b.at(36, 20) == bg && b.at(20, 36) == bg);
    unsigned edge = b.alpha_of(5, 6); // Eckpixel auf dem Bogen: teilweise gedeckt
    CHECK(edge > 0 && edge < 255);
    // vier Ecken spiegelgleich
    for (int y = 0; y < 6; ++y)
        for (int x = 0; x < 6; ++x) {
            uint32_t p = b.at(4 + x, 4 + y);
            CHECK(p == b.at(35 - x, 4 + y) && p == b.at(4 + x, 35 - y) && p == b.at(35 - x, 35 - y));
        }
    CHECK(b.guard_intact());
}

static void test_pill_and_clip()
{
    Buffer b(60, 40);
    auto c = b.canvas();
    c.fill_rounded_rect({ -10, 4, 80, 32 }, 1000, fg); // Pille, ragt links und rechts hinaus
    CHECK(b.at(30, 20) == fg);
    CHECK(b.at(0, 20) == fg);  // Bogen liegt ausserhalb, Mitte der Hoehe ist voll
    CHECK(b.alpha_of(0, 4) < 64); // x = 0 liegt im linken Halbkreis (Mitte 6/20), nur Kante
    CHECK(b.guard_intact());
    Buffer d(40, 40);
    auto e = d.canvas();
    e.set_clip({ 10, 10, 10, 10 });
    e.fill_rounded_rect({ 0, 0, 40, 40 }, 8, fg);
    CHECK(d.at(9, 15) == bg && d.at(15, 15) == fg && d.at(20, 15) == bg);
    CHECK(d.guard_intact());
}

static void test_ring()
{
    Buffer b(40, 40);
    auto c = b.canvas();
    c.stroke_rounded_rect_outside({ 8, 8, 24, 24 }, 6, 2, fg);
    CHECK(b.at(20, 7) == fg && b.at(20, 6) == fg); // 2 px ueber der Oberkante
    CHECK(b.at(20, 5) == bg);
    CHECK(b.at(20, 8) == bg && b.at(20, 20) == bg); // innen unberuehrt
    CHECK(b.at(7, 20) == fg && b.at(32, 20) == fg && b.at(20, 33) == fg);
    unsigned corner = b.alpha_of(8, 8); // in der Rundung des Rings
    CHECK(corner > 0);
    CHECK(b.guard_intact());
}

static void test_stroke()
{
    Buffer b(20, 20);
    auto c = b.canvas();
    float h[] = { 4.5f, 10.5f, 14.5f, 10.5f };
    c.stroke_polyline(h, 2, 1.5f, fg);
    CHECK(b.at(9, 10) == fg);
    CHECK(near(b.alpha_of(9, 9), 64) && near(b.alpha_of(9, 11), 64)); // Abstand 1, Halbbreite 0,75 -> 0,25
    CHECK(near(b.alpha_of(3, 10), 64) && near(b.alpha_of(15, 10), 64)); // runde Enden
    CHECK(b.at(2, 10) == bg && b.at(9, 8) == bg);
    // senkrecht = transponiert
    Buffer v(20, 20);
    auto cv = v.canvas();
    float vv[] = { 10.5f, 4.5f, 10.5f, 14.5f };
    cv.stroke_polyline(vv, 2, 1.5f, fg);
    for (int y = 0; y < 20; ++y)
        for (int x = 0; x < 20; ++x)
            CHECK(b.at(x, y) == v.at(y, x));
    // Gelenk: Knick wird nicht doppelt gemischt
    Buffer k(20, 20);
    auto ck = k.canvas();
    float kk[] = { 4.5f, 10.5f, 10.5f, 10.5f, 10.5f, 4.5f };
    ck.stroke_polyline(kk, 3, 1.5f, fg, 128);
    CHECK(k.at(10, 10) == blend(bg, fg, 128));
    CHECK(b.guard_intact() && v.guard_intact() && k.guard_intact());
}

static void test_shadow()
{
    Buffer b(100, 100);
    auto c = b.canvas();
    Rect menu { 30, 20, 40, 40 };
    c.shadow(menu, 12, 8, 24, 0x00000000, 128);
    int prev = 256;
    for (int y = 68; y < 100; ++y) { // unterhalb, wird nach unten heller
        int v = (b.at(50, y) >> 16) & 255;
        int dark = 0x10 - v;
        CHECK(dark <= prev);
        prev = dark;
    }
    CHECK(b.at(50, 68) != bg);
    CHECK(b.at(50, 99) == bg || ((b.at(50, 99) >> 16) & 255) >= 0x0f);
    CHECK(b.at(2, 2) == bg); // ausser Reichweite
    CHECK(b.at(50, 40) == bg); // verdeckter Innenbereich wird ausgelassen
    CHECK(b.guard_intact());
}

// Feste Testschrift: Glyphe = gefuelltes Rechteck, Vorschub je nach Zeichen.
class BoxFont final : public Font {
public:
    BoxFont() { m_ascent = 10, m_line_height = 13; }
    int loads = 0;

protected:
    void load(uint32_t cp, Glyph& g) override
    {
        ++loads;
        g.advance = cp == 0x2026 ? 9 : (cp == 'i' ? 3 : 7);
        g.left = 0, g.top = 8, g.width = g.advance - 1, g.height = 8;
        g.coverage.assign(static_cast<size_t>(g.width * g.height), 255);
    }
};

static void test_font()
{
    BoxFont f;
    uint32_t text[] = { 'a', 'b', 'i', 'c', 'd', 'e' };
    CHECK(f.measure(text, 6) == 7 * 5 + 3);
    bool ell = true;
    CHECK(f.fit(text, 6, 38, &ell) == 6 && !ell);
    CHECK(f.fit(text, 6, 37, &ell) == 4 && ell); // Platz 37 - 9 ("…") = 28: a b i c = 24, d nicht mehr
    Buffer b(80, 20);
    auto c = b.canvas();
    int end = f.draw(c, 2, 12, text, 6, fg, 30);
    CHECK(end <= 32);
    CHECK(b.at(2, 5) == fg && b.at(2, 3) == bg);
    CHECK(f.loads == 7); // sechs Zeichen und "…", jede Glyphe genau einmal trotz mehrfacher Messung
    CHECK(b.guard_intact());
}

// Review-P3 e (N7-B2b): Glyphen ausserhalb Latin-1 liegen in einer deque. Neue Eintraege verschieben die alten nicht;
// ist der Cache voll (512), faellt der aelteste heraus und wird beim naechsten Bedarf neu geladen.
static void test_glyph_cache()
{
    BoxFont f;
    Glyph const* first = &f.glyph(0x1000);
    for (uint32_t cp = 0x1001; cp < 0x1000 + 300; ++cp)
        f.glyph(cp);
    CHECK(&f.glyph(0x1000) == first); // nach 299 Einfuegungen noch dieselbe Adresse
    CHECK(f.loads == 300);
    for (uint32_t cp = 0x1000 + 300; cp < 0x1000 + 600; ++cp)
        f.glyph(cp);
    CHECK(f.loads == 600);
    CHECK(f.glyph(0x1000).advance == 7); // verdraengt, neu geladen
    CHECK(f.loads == 601);
    CHECK(f.glyph(0x1000 + 599).advance == 7 && f.loads == 601); // juengster Eintrag noch im Cache
}

int main()
{
    test_blend();
    test_rounded_rect();
    test_pill_and_clip();
    test_ring();
    test_stroke();
    test_shadow();
    test_font();
    test_glyph_cache();
    if (failures) {
        std::fprintf(stderr, "chrome-draw: %d Fehler\n", failures);
        return 1;
    }
    std::printf("chrome-draw: alle Pruefungen bestanden\n");
    return 0;
}
