"""Alle Aufrufer von content_origin und visible_reference in den Ladybird-Gastproben passen zur Signatur (K8-Blocker)."""
import ast
from pathlib import Path
import unittest


SCRIPTS = Path(__file__).resolve().parents[1]
# Pflichtargumente: content_origin(picture, background, chrome), visible_reference(reference, scratch, decode, size).
MINIMUM = {"content_origin": 3, "visible_reference": 4}


def calls(path: Path):
    for node in ast.walk(ast.parse(path.read_text(encoding="utf-8"))):
        if not isinstance(node, ast.Call):
            continue
        func = node.func
        name = func.attr if isinstance(func, ast.Attribute) else getattr(func, "id", None)
        # window["content_origin"](...): Subscript mit Textschlüssel
        if isinstance(func, ast.Subscript) and isinstance(func.slice, ast.Constant):
            name = func.slice.value
        if name in MINIMUM:
            yield name, node


class GuestCallerTests(unittest.TestCase):
    def test_aufrufer_uebergeben_chrome_und_groesse(self):
        found = 0
        for path in sorted(SCRIPTS.glob("test-ladybird-*-guest.py")):
            for name, node in calls(path):
                found += 1
                given = len(node.args) + len(node.keywords)
                self.assertGreaterEqual(given, MINIMUM[name], f"{path.name}:{node.lineno} {name} mit {given} Argumenten")
        self.assertGreaterEqual(found, 12)

    def test_kennzahlen_hat_keine_eigene_geometrie(self):
        # K7 nutzt Chrome, content_origin und save_rgb_png der Fensterprobe, keine eigene E2-Kopie (798x519 ohne Leiste).
        names = {n.name for n in ast.walk(ast.parse((SCRIPTS / "test-ladybird-kennzahlen-guest.py").read_text(encoding="utf-8")))
                 if isinstance(n, ast.FunctionDef)}
        self.assertFalse(names & {"content_origin", "save_png"})


if __name__ == "__main__":
    unittest.main()
