import re
import unittest
from html.parser import HTMLParser
from pathlib import Path

SEITEN = Path(__file__).resolve().parents[2] / 'pkgs' / 'ladybird' / 'zehos-seiten'
# Platzhalter von Ladybirds templates/error.html, die der Server ersetzt.
ERLAUBT = {'%failed_url%', '%error_message%'}
FEHLER = ('fehler-ungueltig.html', 'fehler-zertifikat.html', 'fehler-nicht-erreichbar.html')
SEITEN_ALLE = FEHLER + ('start.html',)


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

    def test_kein_skript_ausser_zurueck(self):
        for name in SEITEN_ALLE:
            s = Sammler()
            s.feed(self.lies(name))
            self.assertEqual([], s.skripte, name)
            self.assertEqual([], s.extern, name)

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


if __name__ == '__main__':
    unittest.main()
