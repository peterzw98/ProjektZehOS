// Hosttest fuer UI/ZehOS/ChromeSearch.h (N7-B3): Einordnung Adresse/Suche und Such-URL.
// Bau und Lauf: pkgs/ladybird/tests/chrome-draw/run-host.sh (zieht den Header aus ui-zehos-6-suche.patch).
#include "ChromeSearch.h"

#include <cstdio>

using namespace ZehOS;

static int failures = 0;
#define CHECK(cond)                                                              \
    do {                                                                         \
        if (!(cond)) {                                                           \
            std::fprintf(stderr, "FEHLER %s:%d: %s\n", __FILE__, __LINE__, #cond); \
            ++failures;                                                          \
        }                                                                        \
    } while (0)

static void kind(char const* text, InputKind expected)
{
    if (classify_input(text) != expected) {
        std::fprintf(stderr, "FEHLER Einordnung von \"%s\": %d statt %d\n", text, static_cast<int>(classify_input(text)), static_cast<int>(expected));
        ++failures;
    }
}

int main()
{
    // Aus dem Plan (N7-B3, Abnahme).
    kind("zehos", InputKind::Search);
    kind("zehos.de", InputKind::Address);
    kind("10.0.2.2:8000", InputKind::Address);
    kind("file:///x", InputKind::Address);
    kind("zwei w\xc3\xb6rter", InputKind::Search);
    // Weitere Faelle.
    kind("", InputKind::Empty);
    kind("   ", InputKind::Empty);
    kind("  zehos.de  ", InputKind::Address);
    kind("zehos.de/pfad mit leerzeichen", InputKind::Search);
    kind("https://example.org/a b", InputKind::Search);
    kind("https://example.org", InputKind::Address);
    kind("HTTP://Example.org", InputKind::Address);
    kind("about:blank", InputKind::Address);
    kind("about:newtab", InputKind::Address);
    kind("data:text/html,hallo", InputKind::Address);
    kind("localhost", InputKind::Address);
    kind("localhost:8000", InputKind::Address);
    kind("localhost:8000/x?y=1", InputKind::Address);
    kind("host:8080", InputKind::Address);
    kind("[::1]:8000", InputKind::Address);
    kind("10.0.2.2", InputKind::Address);
    kind("/x/y.html", InputKind::Address);
    kind("c++", InputKind::Search);
    kind("frage: warum", InputKind::Search);
    kind("note:abc", InputKind::Search);
    kind("was ist 1.5", InputKind::Search);
    kind("zehos?q=a.b", InputKind::Search);

    // Anfrage kodieren.
    CHECK(encode_query("zwei w\xc3\xb6rter") == "zwei+w%C3%B6rter");
    CHECK(encode_query("  a&b=c  ") == "a%26b%3Dc");
    CHECK(encode_query("zehos") == "zehos");
    CHECK(encode_query("a+b") == "a%2Bb");
    CHECK(encode_query("x#y?z/") == "x%23y%3Fz%2F");

    // Such-URL.
    CHECK(search_url(default_search_template, "zehos") == "https://www.google.com/search?q=zehos");
    CHECK(search_url(default_search_template, "zwei w\xc3\xb6rter") == "https://www.google.com/search?q=zwei+w%C3%B6rter");
    CHECK(search_url("http://10.0.2.2:8000/s?q={}&x=1", "a b") == "http://10.0.2.2:8000/s?q=a+b&x=1");
    CHECK(search_url("http://10.0.2.2:8000/s?q=", "a b") == "http://10.0.2.2:8000/s?q=a+b");

    if (failures) {
        std::fprintf(stderr, "%d Fehler\n", failures);
        return 1;
    }
    std::puts("test-search: ok");
    return 0;
}
