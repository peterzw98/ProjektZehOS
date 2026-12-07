import re
import unittest
from html.parser import HTMLParser
from pathlib import Path

SEITEN = Path(__file__).resolve().parents[2] / 'pkgs' / 'ladybird' / 'zehos-seiten'
# Platzhalter von Ladybirds templates/error.html, die der Server ersetzt.
ERLAUBT = {'%failed_url%', '%error_message%'}
FEHLER = ('fehler-ungueltig.html', 'fehler-zertifikat.html', 'fehler-nicht-erreichbar.html')
SEITEN_ALLE = FEHLER + ('start.html',)
# Schluessel, die load_error_page (LibWeb/Loader/GeneratedPagesLoader.cpp) setzt.
SCHLUESSEL = {'failed_url': 'https://x.test/a?b=1&amp;c', 'failed_host': 'x.test', 'error_message': 'Fehlertext'}


def source_generator(muster, werte, auf='%', zu='%', esc='\\'):
    """Nachbau von AK::SourceGenerator::append (Ladybird 6fba5b78): unbekannter Schluessel,
    offener Platzhalter oder ungueltiges Escape sind dort VERIFY_NOT_REACHED (WebContent bricht ab)."""
    aus, i, n = [], 0, len(muster)
    while i < n:
        j = i
        while j < n and muster[j] not in (auf, esc):
            j += 1
        aus.append(muster[i:j])
        i = j
        if i >= n:
            break
        if muster[i] == esc:
            if i + 1 >= n or muster[i + 1] not in (auf, esc):
                raise ValueError(f'ungueltiges Escape an Stelle {i}')
            aus.append(muster[i + 1])
            i += 2
            continue
        ende = muster.find(zu, i + 1)
        if ende < 0:
            raise ValueError(f'offener Platzhalter an Stelle {i}')
        schluessel = muster[i + 1:ende]
        if schluessel not in werte:
            raise KeyError(f'unbekannter Schluessel {schluessel!r}')
        aus.append(werte[schluessel])
        i = ende + 1
    return ''.join(aus)


class Sammler(HTMLParser):
    def __init__(self):
        super().__init__()
        self.skripte = []
        self.extern = []

    def handle_starttag(self, tag, attrs):
        a = dict(attrs)
        if tag == 'script':
            self.skripte.append(a)
        for k in ('src', 'href'):
            if a.get(k, '').startswith(('http://', 'https://', '//')) and tag != 'form' and tag != 'a':
                self.extern.append(a[k])
        for k, v in a.items():
            if k.startswith('on'):
                self.skripte.append({k: v})
            if k == 'href' and v.startswith('javascript:') and v != 'javascript:history.back()':
                self.skripte.append({k: v})


class SeitenTests(unittest.TestCase):
    def lies(self, name):
        return (SEITEN / name).read_text(encoding='utf-8')

    def test_fehler_hat_beide_platzhalter_je_einmal(self):
        for name in FEHLER:
            text = self.lies(name)
            self.assertEqual(1, text.count('%error_message%'), name)
            self.assertGreaterEqual(text.count('%failed_url%'), 1, name)

    def test_drei_ausspraegungen_mit_eigenem_titel(self):
        titel = {'fehler-ungueltig.html': 'Adresse ungültig', 'fehler-zertifikat.html': 'Verbindung nicht sicher',
                 'fehler-nicht-erreichbar.html': 'Server nicht erreichbar'}
        for name, t in titel.items():
            self.assertIn('<title>' + t + '</title>', self.lies(name), name)
            self.assertIn('<h2>' + t if t != 'Adresse ungültig' else 'Diese Adresse ist ungültig', self.lies(name), name)

    def test_start_hat_label_und_footer(self):
        text = self.lies('start.html')
        self.assertIn('aria-label=', text)
        self.assertIn('Ladybird @LADYBIRD_COMMIT@', text)

    def test_nur_bekannte_platzhalter(self):
        for name in SEITEN_ALLE:
            gefunden = set(re.findall(r'%[a-z_]+%', self.lies(name)))
            self.assertLessEqual(gefunden, ERLAUBT, name)

    def test_start_hat_suchfeld_und_keine_platzhalter(self):
        text = self.lies('start.html')
        self.assertIn('name="q"', text)
        self.assertEqual([], re.findall(r'%[a-z_]+%', text))

    def test_fehlerseiten_ueberstehen_platzhalterlogik(self):
        for name in FEHLER:
            text = source_generator(self.lies(name), SCHLUESSEL)
            self.assertIn('height:100%;', text, name)
            self.assertIn('<p>Fehlertext</p>', text, name)
            self.assertNotIn('%failed_url%', text, name)

    def test_nachbau_erkennt_unescapetes_prozent(self):
        # Gegenprobe zum Review-Befund N7-B2b: so stand es vorher in den Fehlerseiten.
        with self.assertRaises(KeyError):
            source_generator('html { height:100%; color:red; } <p>%error_message%</p>', SCHLUESSEL)
        self.assertEqual('100% x', source_generator('100\\% %failed_host%', {'failed_host': 'x'}))

    def test_start_geht_nicht_durch_platzhalterlogik(self):
        # start.html wird als statische about:newtab-Seite ausgeliefert; ein Escape bliebe dort
        # woertlich stehen und machte das CSS ungueltig.
        self.assertNotIn('\\', self.lies('start.html'))

    def test_kein_skript_ausser_zurueck(self):
        # start.html hat seit ui-zehos-16 ein Skript fuer die Suche (test_start_sucht_ueber_about_suche).
        for name in FEHLER:
            s = Sammler()
            s.feed(self.lies(name))
            self.assertEqual([], s.skripte, name)
            self.assertEqual([], s.extern, name)

    def test_einstellungen_ist_deutsch_ohne_fremdquellen_und_spricht_mit_dem_frontend(self):
        text = self.lies('einstellungen.html')
        self.assertIn('lang="de"', text)
        self.assertIn('charset="utf-8"', text)
        s = Sammler()
        s.feed(text)
        self.assertEqual([], s.extern)
        self.assertEqual([], re.findall(r'%[a-z_]+%', text))
        # Nachrichten und Schluessel wie in main.cpp (ui-zehos-12-einstellungen.patch).
        for wort in ('ladybird.sendMessage', '"laden"', '"setzen"', 'WebUILoaded', 'WebUIMessage', '"einstellungen"',
                     'schluessel', 'startseite', 'suchmaschinen'):
            self.assertIn(wort, text, wort)
        for fam in re.findall(r'font(?:-family)?:[^;}]*', text):
            if 'DejaVu' not in fam and 'inherit' not in fam:
                self.assertNotRegex(fam, r'(Arial|Helvetica|Segoe|Roboto)')

    def test_verlauf_ist_deutsch_und_spricht_mit_dem_frontend(self):
        # ui-zehos-14: Nachrichten wie UI/ZehOS/ChromeHistoryPage.h (Portierung von UI/Qt/HistoryPage.cpp).
        text = self.lies('verlauf.html')
        self.assertIn('lang="de"', text)
        s = Sammler()
        s.feed(text)
        self.assertEqual([], s.extern)
        for wort in ('"loadHistoryEntries"', '"removeHistoryEntry"', '"forgetHistorySite"', '"verlaufGeleert"', 'requestId',
                     'hasMore', 'hinweis', 'WebUILoaded', 'WebUIMessage', 'Eintrag entfernen', 'Website vergessen', 'Heute', 'Gestern'):
            self.assertIn(wort, text, wort)
        # Eintraege nur als Text; Links nur fuer http, https und file.
        self.assertNotIn('innerHTML', text)
        self.assertIn('/^(https?|file):\\/\\//i', text)

    def test_einstellungen_ohne_auswahlfeld(self):
        # Das ZehOS-Frontend zeichnet kein <select>-Popup (on_request_select_dropdown ist nicht gesetzt);
        # die Suchmaschine wird deshalb ueber Radioknoepfe gewaehlt, gebaut aus "suchmaschinen" per textContent.
        text = self.lies('einstellungen.html')
        self.assertNotRegex(text, r'(?i)<select\b')
        self.assertIn('o.type = "radio"', text)
        self.assertIn('o.name = "suche"', text)
        self.assertIn('set("suche", o.value)', text)
        self.assertNotIn('innerHTML', text)

    def test_einstellungen_loescht_verlauf_zweistufig(self):
        text = self.lies('einstellungen.html')
        self.assertIn('send("verlauf_loeschen")', text)
        self.assertIn('Wirklich löschen?', text)
        self.assertEqual(1, text.count('send("verlauf_loeschen")'))

    def test_verlauf_patch_haken_und_grenzen(self):
        patch = (SEITEN.parent / 'patches' / 'ui-zehos-14-verlauf.patch').read_text(encoding='utf-8')
        for wort in ('host->did_visit_page(url, title, transition)', 'host->did_change_visited_page_title(url, title)',
                     'm_host->did_clear_history_since(since)', 'add_application_page("history"_string',
                     'consume_user_activation()', 'take_open_history()', 'Key_H', 'LibDatabase',
                     'max_age_days = 90', 'max_entries = 10000', 'max_database_bytes = 16ull * 1024 * 1024'):
            self.assertIn(wort, patch, wort)

    def test_absturz_vertraut_dem_fragment_nicht(self):
        # Sicherheitsfix ui-zehos-13: Das Ziel kommt vom Frontend ("laden" -> "absturz"), "neu_laden" traegt keine Adresse.
        text = self.lies('absturz.html')
        self.assertNotIn('location.hash', text)
        self.assertNotIn('location.href', text)
        for wort in ('WebUILoaded', 'sendMessage("laden")', 'sendMessage("neu_laden")', '"absturz"', 'textContent'):
            self.assertIn(wort, text, wort)
        self.assertNotRegex(text, r'sendMessage\("neu_laden",')
        self.assertNotIn('innerHTML', text)

    def test_absturz_patch_merkt_ziel_je_view(self):
        patch = (SEITEN.parent / 'patches' / 'ui-zehos-13-absturzseite.patch').read_text(encoding='utf-8')
        neu = '\n'.join(z[1:] for z in patch.splitlines() if z.startswith('+') and not z.startswith('+++') and not z[1:].lstrip().startswith('//'))
        self.assertIn('crash_targets', neu)
        self.assertIn('view_id()', neu)
        # Keine Adresse aus der Nachricht und kein Fragment in der Absturzadresse.
        self.assertNotIn('get_string("url"', neu)
        self.assertNotIn('about:absturz#', neu)
        # Schleifensperre: Absturz der Absturzseite laedt nichts neu.
        self.assertIn('is_crash_page(*failed)', neu)

    def test_absturz_folge_patch(self):
        # ui-zehos-15: Merker je View gegen die Schleife, Ziel bis zum Commit, zweiter Klick wirkt.
        patch = (SEITEN.parent / 'patches' / 'ui-zehos-15-absturz-folge.patch').read_text(encoding='utf-8')
        zeilen = [z for z in patch.splitlines() if not z.startswith(('+++', '---')) and not z[1:].lstrip().startswith('//')]
        neu = '\n'.join(z[1:] for z in zeilen if z.startswith('+'))
        alt = '\n'.join(z[1:] for z in zeilen if z.startswith('-'))
        self.assertIn('HashTable<u64> crash_page_loading', neu)
        self.assertIn('crash_page_loading.set(origin->view_id())', neu)
        self.assertIn('crash_page_loading.remove(origin->view_id())', neu)
        self.assertIn('crash_page_loading.remove(closed->view_id())', neu)
        self.assertIn('on_top_level_navigation_commit = [&, origin = &view]', neu)
        self.assertIn('crash_targets.remove(id)', neu)
        self.assertIn('crash_targets.take(', alt)
        self.assertNotIn('crash_targets.take(', neu)

    def test_patches_in_versionsreihenfolge(self):
        rezept = SEITEN.parent
        readme = (rezept / 'README.md').read_text(encoding='utf-8')
        self.assertIn('sort -V', readme)
        self.assertNotIn('for patch in "$recipe"/patches/*.patch', readme)
        namen = [p.name for p in rezept.joinpath('patches').glob('ui-zehos-*.patch')]
        nummer = lambda n: int(re.match(r'ui-zehos-(\d+)-', n).group(1))
        # Shell-Glob sortiert lexikalisch: 10 vor 2. Die Versionsreihenfolge muss aufsteigen.
        self.assertLess(sorted(namen).index('ui-zehos-10-zoom-dunkel-neuer-tab.patch'), sorted(namen).index('ui-zehos-2-input.patch'))
        versions = sorted(namen, key=lambda n: (nummer(n), n))
        self.assertEqual(sorted(nummer(n) for n in namen), [nummer(n) for n in versions])

    def test_deutsch_und_utf8(self):
        for name in SEITEN_ALLE:
            text = self.lies(name)
            self.assertIn('lang="de"', text)
            self.assertIn('charset="utf-8"', text)

    def test_nur_dejavu_schriften(self):
        for name in SEITEN_ALLE:
            for fam in re.findall(r'font(?:-family)?:[^;}]*', self.lies(name)):
                if 'DejaVu' in fam or 'inherit' in fam:
                    continue
                self.assertNotRegex(fam, r'(Arial|Helvetica|Segoe|Roboto)', name)


    def test_start_sucht_ueber_about_suche(self):
        # ui-zehos-16: kein festes Google mehr; einziges Skript fuehrt nach about:suche.
        text = self.lies('start.html')
        self.assertNotIn('google', text.lower())
        self.assertIn('"about:suche?q=" + encodeURIComponent(q)', text)
        self.assertIn('preventDefault()', text)
        s = Sammler()
        s.feed(text)
        self.assertEqual(1, len(s.skripte))
        self.assertEqual([], s.extern)

    def test_suche_ersetzt_sich_mit_dem_ziel_des_frontends(self):
        text = self.lies('suche.html')
        for wort in ('ladybird.sendMessage("suchen", { q })', 'WebUILoaded', 'WebUIMessage', '"ziel"', 'location.replace(', 'textContent'):
            self.assertIn(wort, text, wort)
        self.assertNotIn('innerHTML', text)
        self.assertNotIn('location.href', text)

    def test_grenzen_patch_suche(self):
        patch = (SEITEN.parent / 'patches' / 'ui-zehos-16-grenzen.patch').read_text(encoding='utf-8')
        neu = '\n'.join(z[1:] for z in patch.splitlines() if z.startswith('+') and not z.startswith('+++') and not z[1:].lstrip().startswith('//'))
        self.assertIn('add_application_page("suche"_string', neu)
        self.assertIn('chrome.search_target(', neu)
        self.assertIn('is_one_of("http"sv, "https"sv)', neu)
        self.assertIn('> 2048', neu)
        # Adressfeld und Startseite nehmen dieselbe Vorlage (eine Stelle in Chrome::search_target).
        self.assertIn('std::string Chrome::search_target(std::string_view text) const', neu)


if __name__ == '__main__':
    unittest.main()
