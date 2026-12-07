// Hosttest fuer ChromeSettings.h und den Menue-Knopf in ChromeBar.h (N7-B Paket 3, ui-zehos-12-einstellungen.patch).
// Braucht ChromeBar.h nach allen Leisten-Patches bis 12 (run-host.sh baut diesen Stand).
#include "ChromeBar.h"
#include "ChromeSettings.h"

#include <cstdio>
#include <cstdlib>
#include <fstream>
#include <sstream>
#include <sys/stat.h>
#include <unistd.h>
#include <vector>

using namespace ZehOS;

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

static std::string slurp(std::string const& path)
{
    std::ifstream in(path);
    std::stringstream out;
    out << in.rdbuf();
    return out.str();
}

int main()
{
    // Werte pruefen.
    Settings::Values values;
    CHECK(!values.dark && values.homepage.empty() && values.engine == "google");
    CHECK(Settings::apply(values, "design", "dunkel") && values.dark);
    CHECK(!Settings::apply(values, "design", "blau") && values.dark);
    CHECK(Settings::apply(values, "startseite", "https://example.org/"));
    CHECK(!Settings::apply(values, "startseite", "javascript:alert(1)") && values.homepage == "https://example.org/");
    CHECK(!Settings::apply(values, "startseite", "https://a/\nb"));
    CHECK(Settings::apply(values, "startseite", "") && values.homepage.empty());
    CHECK(Settings::apply(values, "suche", "duckduckgo") && values.engine == "duckduckgo");
    CHECK(!Settings::apply(values, "suche", "unbekannt") && values.engine == "duckduckgo");
    CHECK(!Settings::apply(values, "gibtsnicht", "x"));
    for (auto const& engine : Settings::engines) {
        CHECK(engine.url.starts_with("https://") && engine.url.find("{}") != std::string_view::npos);
        CHECK(Settings::find_engine(engine.id) == &engine);
    }

    // Ablage in einem frischen Home.
    char home[] = "/tmp/zehos-settings-XXXXXX";
    CHECK(mkdtemp(home) != nullptr);
    {
        Settings::Store store(home);
        CHECK(store.load() == Settings::Result::Ok && store.writable());
        CHECK(!store.values().dark && store.values().engine == "google");
        CHECK(store.set("design", "dunkel") == Settings::Result::Ok);
        CHECK(store.set("suche", "bing") == Settings::Result::Ok);
        CHECK(store.set("startseite", "https://example.org/start") == Settings::Result::Ok);
        CHECK(store.set("design", "grau") == Settings::Result::Invalid && store.values().dark);
    }
    {
        Settings::Store store(home);
        CHECK(store.load() == Settings::Result::Ok);
        CHECK(store.values().dark && store.values().engine == "bing" && store.values().homepage == "https://example.org/start");
    }
    // Kaputte Zeilen werden einzeln ueberlesen, gueltige bleiben.
    std::string file = std::string(home) + "/.ladybird/einstellungen.tsv";
    {
        std::ofstream out(file, std::ios::trunc);
        out << "design\thell\nsuche\tnirgends\nmuell ohne tab\nstartseite\tftp://x\n";
    }
    {
        Settings::Store store(home);
        CHECK(store.load() == Settings::Result::Ok);
        CHECK(!store.values().dark && store.values().engine == "google" && store.values().homepage.empty());
    }
    // load()-Grenzen: CR/LF-Zeilen, Datei ueber 16 KiB, Symlink und Nicht-regulaeres (Verzeichnis) -> IoError.
    {
        std::ofstream out(file, std::ios::trunc | std::ios::binary);
        out << "design\tdunkel\r\nsuche\tbing\r\n";
    }
    {
        Settings::Store store(home);
        CHECK(store.load() == Settings::Result::Ok && store.values().dark && store.values().engine == "bing");
    }
    {
        std::ofstream out(file, std::ios::trunc | std::ios::binary);
        out << "design\tdunkel\n" << std::string(16 * 1024, 'x');
    }
    {
        Settings::Store store(home);
        CHECK(store.load() == Settings::Result::IoError && !store.values().dark);
    }
    std::string target = std::string(home) + "/ziel.tsv";
    {
        std::ofstream out(target, std::ios::trunc);
        out << "design\tdunkel\n";
    }
    CHECK(unlink(file.c_str()) == 0 && symlink(target.c_str(), file.c_str()) == 0);
    {
        Settings::Store store(home);
        CHECK(store.load() == Settings::Result::IoError && !store.values().dark);
    }
    CHECK(unlink(file.c_str()) == 0 && mkdir(file.c_str(), 0700) == 0);
    {
        Settings::Store store(home);
        CHECK(store.load() == Settings::Result::IoError);
    }
    CHECK(rmdir(file.c_str()) == 0);
    {
        std::ofstream out(file, std::ios::trunc);
        out << "design\thell\n";
    }
    // Schreibgeschuetztes Verzeichnis: lesbar, aber nicht schreibbar, set() -> ReadOnly (als root nicht pruefbar).
    if (geteuid() != 0) {
        std::string directory = std::string(home) + "/.ladybird";
        CHECK(chmod(directory.c_str(), 0500) == 0);
        Settings::Store store(home);
        CHECK(store.load() == Settings::Result::Ok && !store.writable());
        CHECK(store.set("design", "dunkel") == Settings::Result::ReadOnly && store.values().dark);
        CHECK(chmod(directory.c_str(), 0700) == 0);
    }
    // Keine Temp-Datei bleibt liegen.
    {
        Settings::Store store(home);
        store.load();
        store.set("design", "dunkel");
        auto text = slurp(file);
        CHECK(text == "design\tdunkel\nstartseite\t\nsuche\tgoogle\n");
    }
    // Ohne Home: nur Speicher, Wert gilt trotzdem.
    {
        Settings::Store store("");
        CHECK(store.load() == Settings::Result::ReadOnly && !store.writable());
        CHECK(store.set("suche", "brave") == Settings::Result::ReadOnly && store.values().engine == "brave");
    }
    std::string cleanup = std::string("rm -rf ") + home;
    CHECK(std::system(cleanup.c_str()) == 0);

    // Menue-Knopf: das Feld wird um 40 Pixel schmaler, der Download-Knopf (40) sitzt links daneben.
    BlockFont font;
    ChromeBar bar(ChromeLevel::P3, font, false);
    std::vector<uint32_t> pixels(800 * 200);
    bar.paint(pixels.data(), 800, 200, 800);
    auto plain = bar.part_rect(ChromeBar::Part::Field).right();
    bar.set_menu_button_visible(true);
    CHECK(bar.menu_button_visible());
    CHECK(bar.part_rect(ChromeBar::Part::Field).right() == plain - 40);
    bar.set_download_button_visible(true);
    CHECK(bar.part_rect(ChromeBar::Part::Field).right() == plain - 80);
    bar.set_dark(true);
    bar.paint(pixels.data(), 800, 200, 800);

    if (failures) {
        std::fprintf(stderr, "%d Fehler\n", failures);
        return 1;
    }
    std::puts("test-settings: ok");
    return 0;
}
