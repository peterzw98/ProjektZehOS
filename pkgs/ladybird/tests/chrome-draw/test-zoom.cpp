// Hosttest fuer Zoom-Pille und Dunkel-Schalter in ChromeBar.h (N7-B Paket 1, ui-zehos-10-zoom-dunkel-neuer-tab.patch).
// Braucht ChromeBar.h nach den Patches 5, 6-suche, 8, 9 und 10 (run-host.sh baut diesen Stand).
#include "ChromeBar.h"

#include <cstdio>
#include <vector>

using namespace ZehOS;
using Pointer = ChromeBar::Pointer;
using Part = ChromeBar::Part;

static int failures = 0;
#define CHECK(cond)                                                              \
    do {                                                                         \
        if (!(cond)) {                                                           \
            std::fprintf(stderr, "FEHLER %s:%d: %s\n", __FILE__, __LINE__, #cond); \
            ++failures;                                                          \
        }                                                                        \
    } while (0)

class BlockFont final : public Draw::Font {
public:
    BlockFont() { m_ascent = 12, m_line_height = 15; }

protected:
    void load(uint32_t, Draw::Glyph& g) override
    {
        g.advance = 7, g.left = 0, g.top = 10, g.width = 6, g.height = 10;
        g.coverage.assign(60, 255);
    }
};

int main()
{
    BlockFont font;
    for (auto level : { ChromeLevel::P1, ChromeLevel::P3 }) {
        ChromeBar bar(level, font, false);
        std::vector<uint32_t> pixels(800 * 200);
        bar.paint(pixels.data(), 800, 200, 800);
        // 100 %: keine Pille, Klick ins Feld oeffnet die Zeile.
        CHECK(bar.zoom_rect(800).w == 0);
        // Pille nur bei Zoom != 100 %.
        bar.set_zoom_percent(110);
        auto pill = bar.zoom_rect(800);
        CHECK(pill.w > 0);
        CHECK(bar.part_rect(Part::Field).contains(pill.x, pill.y));
        CHECK(bar.part_rect(Part::Field).contains(pill.right() - 1, pill.bottom() - 1));
        auto star = bar.bookmark_star(800);
        if (star.w)
            CHECK(pill.right() <= star.x);
        // Klick auf die Pille setzt zurueck und oeffnet das Feld nicht.
        int x = pill.x + pill.w / 2, y = pill.y + pill.h / 2;
        auto down = bar.handle_pointer(Pointer::Down, x, y, 1);
        CHECK(down.consumed && down.command == ChromeBar::Command::None);
        auto up = bar.handle_pointer(Pointer::Up, x, y, 1);
        CHECK(up.command == ChromeBar::Command::ResetZoom);
        CHECK(!bar.editing());
        // Zeichnen mit Pille und dunklem Thema stuerzt nicht und aendert das Bild.
        bar.paint(pixels.data(), 800, 200, 800);
        auto light = pixels;
        bar.set_dark(true);
        CHECK(bar.redraw_pending());
        bar.paint(pixels.data(), 800, 200, 800);
        CHECK(pixels != light);
        // Zu schmales Fenster: keine Pille.
        CHECK(bar.zoom_rect(240).w == 0);
        bar.set_zoom_percent(100);
        CHECK(bar.zoom_rect(800).w == 0);
    }
    if (failures) {
        std::fprintf(stderr, "test-zoom: %d Fehler\n", failures);
        return 1;
    }
    std::puts("test-zoom: alle Pruefungen bestanden");
    return 0;
}
