// Hosttest fuer Zwischenablage der Adresszeile und Vollbild-Ausblendung in ChromeBar.h (N7-B Paket 6, ui-zehos-11-zwischenablage-vollbild.patch).
#include "ChromeBar.h"

#include <cstdio>
#include <string>
#include <vector>

using namespace ZehOS;
using Key = ChromeBar::Key;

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

static std::vector<uint32_t> cps(std::string const& s) { return { s.begin(), s.end() }; }

int main()
{
    BlockFont font;
    ChromeBar bar(ChromeLevel::P3, font, false);
    CHECK(bar.height() == 116 && !bar.hidden());

    // Ohne offene Zeile: nichts zu kopieren, Einfuegen wirkungslos.
    CHECK(!bar.field_editing());
    CHECK(bar.copy(false).empty());
    bar.paste(cps("abc"));
    CHECK(bar.text().empty());

    bar.handle_key(Key::FocusAddress, 0, false);
    CHECK(bar.field_editing());
    for (char c : std::string("hallo"))
        bar.handle_key(Key::Text, static_cast<uint32_t>(c), false);
    // Ohne Auswahl bleibt Kopieren leer; Alles waehlen, Kopieren und Ausschneiden.
    CHECK(bar.copy(false).empty());
    bar.handle_key(Key::SelectAll, 0, false);
    CHECK(bar.copy(false) == cps("hallo") && bar.text() == cps("hallo"));
    CHECK(bar.copy(true) == cps("hallo") && bar.text().empty() && bar.cursor() == 0 && !bar.selected());

    // Einfuegen an der Schreibmarke, Steuerzeichen (Zeilenumbruch) fallen weg.
    bar.paste(cps("ab\ncd\r"));
    CHECK(bar.text() == cps("abcd") && bar.cursor() == 4);
    bar.handle_key(Key::Left, 0, false);
    bar.paste(cps("XY"));
    CHECK(bar.text() == cps("abcXYd") && bar.cursor() == 5);
    // Auswahl wird ersetzt.
    bar.handle_key(Key::SelectAll, 0, false);
    bar.paste(cps("neu"));
    CHECK(bar.text() == cps("neu") && !bar.selected());
    // Grenze 2048 Zeichen.
    bar.paste(std::vector<uint32_t>(3000, 'x'));
    CHECK(bar.text().size() == 2048);

    // Vollbild: Leiste hat Hoehe 0 und zeichnet nicht mehr in den Treffer; Wiederkehr stellt die Hoehe her.
    bar.set_hidden(true);
    CHECK(bar.height() == 0 && bar.hidden());
    CHECK(!bar.handle_pointer(ChromeBar::Pointer::Down, 10, 10, 1).consumed);
    bar.set_hidden(false);
    CHECK(bar.height() == 116);

    if (failures)
        return 1;
    std::printf("test-clipboard: ok\n");
    return 0;
}
