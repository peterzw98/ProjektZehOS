// Hosttest fuer UI/ZehOS/ChromeBar.h und ChromeIcons.h (N7-B1): Raster, Tastatur, Zeiger, Ladebalken, Zeichnen.
// Bau und Lauf: pkgs/ladybird/tests/chrome-draw/run-host.sh (zieht die Header aus ui-zehos-5-leiste.patch).
// Optional: test-bar <ausgabe.ppm> schreibt das P1-Leistenbild (ruhend, hell) fuer die Referenz-PNG.
#include "ChromeBar.h"

#include <cstdio>
#include <vector>

using namespace ZehOS;
using Key = ChromeBar::Key;
using Command = ChromeBar::Command;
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

// Feste Ersatzglyphen: jedes Zeichen 7 px breit, ein voller Block.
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

static std::vector<uint32_t> u32(char const* s)
{
    std::vector<uint32_t> out;
    while (*s)
        out.push_back(static_cast<unsigned char>(*s++));
    return out;
}

static void type(ChromeBar& bar, char const* s)
{
    while (*s)
        bar.handle_key(Key::Text, static_cast<unsigned char>(*s++), false);
}

static void test_grid()
{
    BlockFont font;
    ChromeBar p1(ChromeLevel::P1, font, false), p3(ChromeLevel::P3, font, false);
    p1.set_width(800), p3.set_width(800);
    CHECK(p1.height() == 44 && p3.height() == 116);
    auto back = p1.part_rect(Part::Back), fwd = p1.part_rect(Part::Forward), reload = p1.part_rect(Part::Reload), field = p1.part_rect(Part::Field);
    CHECK(back.x == 8 && fwd.x == 44 && reload.x == 80 && back.w == 32 && back.y == 6);
    CHECK(field.x == 124 && field.right() == 792); // Feld 124-791 (Entwurf, Raster P1)
    CHECK(p3.part_rect(Part::Back).y == 46);
}

static void test_keys()
{
    BlockFont font;
    ChromeBar bar(ChromeLevel::P1, font, true);
    bar.set_width(800);
    bar.update(u32("http://10.0.2.2:8000/static.html"), false, true, false, 0);
    // Ruhend: Alt+Links, Alt+Rechts (Vor nicht moeglich), F5; anderes geht an die Seite.
    CHECK(bar.handle_key(Key::HistoryBack, 0, false).command == Command::Back);
    auto fwd = bar.handle_key(Key::HistoryForward, 0, false);
    CHECK(fwd.consumed && fwd.command == Command::None);
    CHECK(bar.handle_key(Key::Reload, 0, false).command == Command::Reload);
    CHECK(bar.handle_key(Key::Reload, 0, true).command == Command::None);
    CHECK(!bar.handle_key(Key::Text, 'a', false).consumed);
    CHECK(!bar.handle_key(Key::Escape, 0, false).consumed); // zweites Esc erreicht ZehOS
    // Strg+L: Adresse ausgewaehlt, Tippen ersetzt sie.
    CHECK(bar.handle_key(Key::FocusAddress, 0, false).consumed);
    CHECK(bar.editing() && bar.selected() && bar.text() == bar.url());
    type(bar, "zehos.de");
    CHECK(bar.text() == u32("zehos.de") && bar.cursor() == 8 && !bar.selected());
    bar.handle_key(Key::Left, 0, false);
    bar.handle_key(Key::Left, 0, false);
    bar.handle_key(Key::Backspace, 0, false);
    CHECK(bar.text() == u32("zehosde") && bar.cursor() == 5);
    bar.handle_key(Key::Home, 0, false);
    bar.handle_key(Key::Delete, 0, false);
    CHECK(bar.text() == u32("ehosde") && bar.cursor() == 0);
    bar.handle_key(Key::End, 0, false);
    CHECK(bar.cursor() == 6);
    CHECK(bar.handle_key(Key::Return, 0, false).command == Command::Load);
    // Abgelehnt: rot mit Grund, Zeile offen; Tippen nimmt den Fehler weg.
    bar.reject(u32("Keine gueltige Adresse."));
    CHECK(bar.invalid() && bar.editing());
    type(bar, "x");
    CHECK(!bar.invalid());
    // Esc schliesst die Zeile.
    CHECK(bar.handle_key(Key::Escape, 0, false).consumed);
    CHECK(!bar.editing() && bar.text().empty());
}

static void test_focus()
{
    BlockFont font;
    ChromeBar bar(ChromeLevel::P1, font, false);
    bar.set_width(800);
    bar.update(u32("https://a.example/"), true, false, true, 0);
    bar.handle_key(Key::FocusAddress, 0, false);
    CHECK(bar.focus() == Part::Field);
    bar.handle_key(Key::Tab, 0, false);
    CHECK(bar.focus() == Part::Forward); // Zurueck ist aus und wird uebersprungen
    CHECK(bar.handle_key(Key::Return, 0, false).command == Command::Forward);
    bar.handle_key(Key::Tab, 0, false);
    CHECK(bar.focus() == Part::Reload);
    CHECK(bar.handle_key(Key::Text, ' ', false).command == Command::Stop); // laedt: Neu laden ist Stopp
    bar.handle_key(Key::BackTab, 0, false);
    bar.handle_key(Key::BackTab, 0, false);
    CHECK(bar.focus() == Part::Field);
}

static void test_pointer()
{
    BlockFont font;
    ChromeBar bar(ChromeLevel::P1, font, false);
    bar.set_width(800);
    bar.update(u32("http://h/"), false, true, true, 0);
    // Klick auf die Rasterpunkte wirkt wie die Tasten (Abnahme N7-B1).
    for (auto [x, command] : { std::pair { 24, Command::Back }, std::pair { 60, Command::Forward }, std::pair { 96, Command::Reload } }) {
        CHECK(bar.handle_pointer(Pointer::Move, x, 22, 0).consumed);
        CHECK(bar.handle_pointer(Pointer::Down, x, 22, 1).command == Command::None);
        CHECK(bar.handle_pointer(Pointer::Up, x, 22, 1).command == command);
    }
    // Druecken auf Zurueck, Loslassen auf Vor: nichts.
    bar.handle_pointer(Pointer::Down, 24, 22, 1);
    CHECK(bar.handle_pointer(Pointer::Up, 60, 22, 1).command == Command::None);
    // Seite: y >= 44 gehoert nicht der Leiste.
    CHECK(!bar.handle_pointer(Pointer::Move, 24, 44, 0).consumed);
    CHECK(bar.hover() == Part::None);
    // Klick ins Feld oeffnet die Zeile, Klick in die Seite schliesst sie und geht an die Seite.
    bar.handle_pointer(Pointer::Down, 300, 22, 1);
    bar.handle_pointer(Pointer::Up, 300, 22, 1);
    CHECK(bar.editing() && bar.selected());
    // Zweiter Klick setzt den Cursor: Text beginnt bei x 160, 7 px je Zeichen.
    bar.handle_pointer(Pointer::Down, 160 + 7 * 3 + 1, 22, 1);
    CHECK(!bar.selected() && bar.cursor() == 3);
    CHECK(!bar.handle_pointer(Pointer::Down, 300, 200, 1).consumed);
    CHECK(!bar.editing());
}

static void test_load_bar()
{
    BlockFont font;
    ChromeBar bar(ChromeLevel::P1, font, false);
    bar.set_width(800);
    bar.update(u32("http://h/"), true, false, false, 1000);
    CHECK(bar.load_step() == 1);
    bar.take_redraw();
    int redraws = 0;
    for (long long t = 1000; t <= 6000; t += 16) {
        bar.tick(t);
        redraws += bar.take_redraw();
    }
    CHECK(bar.load_step() == ChromeBar::load_steps - 1);
    CHECK(redraws == ChromeBar::load_steps - 2); // Stufen 2..7, nie oefter als alle 120 ms
    bar.update(u32("http://h/"), false, false, false, 6000);
    CHECK(bar.load_step() == 0 && bar.take_redraw());
}

static void test_paint(char const* ppm)
{
    BlockFont font;
    int w = 800, h = 120, stride = 808;
    std::vector<uint32_t> px(static_cast<size_t>(stride) * h, 0xdeadbeef);
    ChromeBar bar(ChromeLevel::P1, font, false);
    bar.update(u32("https://de.wikipedia.org/wiki/ZehOS"), false, true, false, 0);
    bar.paint(px.data(), w, h, stride);
    auto const& t = chrome_theme(false);
    CHECK(px[0] == t.bar);
    CHECK(px[43 * stride + 400] == t.line);
    CHECK(px[44 * stride] == 0xdeadbeef);         // Seite unberuehrt
    CHECK(px[22 * stride + 803] == 0xdeadbeef);   // Rand neben dem Bild unberuehrt
    CHECK(px[22 * stride + 130] == t.field);      // Feld
    bool icon = false;
    for (int y = 14; y < 30; ++y)
        for (int x = 16; x < 32; ++x)
            icon |= px[y * stride + x] != t.bar;
    CHECK(icon); // Zurueck-Pfeil gezeichnet
    if (ppm) {
        if (FILE* f = std::fopen(ppm, "wb")) {
            std::fprintf(f, "P6\n%d %d\n255\n", w, 44);
            for (int y = 0; y < 44; ++y)
                for (int x = 0; x < w; ++x) {
                    uint32_t p = px[y * stride + x];
                    unsigned char rgb[3] = { static_cast<unsigned char>(p >> 16), static_cast<unsigned char>(p >> 8), static_cast<unsigned char>(p) };
                    std::fwrite(rgb, 1, 3, f);
                }
            std::fclose(f);
        }
    }
    // Ungueltig: Sprechblase unter der Leiste, im Bild.
    bar.handle_key(Key::FocusAddress, 0, false);
    bar.reject(u32("Keine gueltige Adresse."));
    std::fill(px.begin(), px.end(), 0x00123456);
    bar.paint(px.data(), w, h, stride);
    CHECK(px[(48 + 17) * stride + 130] == t.bar);
    // Alle 15 Symbole zeichnen etwas und bleiben in ihrem 16-px-Feld (plus Strichrand).
    for (int i = 0; i <= static_cast<int>(Icons::Icon::File); ++i) {
        std::vector<uint32_t> cell(32 * 32, 0);
        Draw::Canvas c(cell.data(), 32, 32, 32);
        Icons::draw(c, static_cast<Icons::Icon>(i), 8, 8, 0xffffff);
        int inside = 0, outside = 0;
        for (int y = 0; y < 32; ++y)
            for (int x = 0; x < 32; ++x)
                if (cell[y * 32 + x])
                    (x >= 7 && x < 25 && y >= 7 && y < 25 ? inside : outside)++;
        CHECK(inside > 8 && outside == 0);
    }
}

int main(int argc, char** argv)
{
    test_grid();
    test_keys();
    test_focus();
    test_pointer();
    test_load_bar();
    test_paint(argc > 1 ? argv[1] : nullptr);
    if (failures) {
        std::fprintf(stderr, "test-bar: %d Fehler\n", failures);
        return 1;
    }
    std::puts("test-bar: alle Pruefungen bestanden");
    return 0;
}
