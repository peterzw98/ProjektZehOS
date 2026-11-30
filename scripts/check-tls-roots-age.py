#!/usr/bin/env python3
"""Prüft das Alter des eingebetteten TLS-Wurzelbundles anhand des Standdatums in dessen Kopfzeile.

Regel und Begründung der Grenze: docs/regeln/VERSION.md, Abschnitt "TLS-Wurzelbundle". Befunde erscheinen als
GitHub-Annotation und in der Laufzusammenfassung. Ob ein Befund den Lauf scheitern lässt, bestimmt --fail-on; ohne
Angabe warnt das Skript nur (Exit 0). Exit 2 bei falschem Aufruf.
"""

import argparse
from datetime import datetime, timedelta, timezone
import os
from pathlib import Path
import sys

BUNDLE = 'ProjektZeh/ThirdParty/CosmosHttp/cacert.pem'
ROOT = Path(__file__).resolve().parents[1]
# Größter Abstand zweier Bundle-Stände auf https://curl.se/docs/caextract.html (09/2025 bis 11/2026): 107 Tage.
MAX_DAYS = 120
MARKER = 'Certificate data from Mozilla as of:'
MONTHS = ('Jan', 'Feb', 'Mar', 'Apr', 'May', 'Jun', 'Jul', 'Aug', 'Sep', 'Oct', 'Nov', 'Dec')


def parse_bundle_date(data):
    """Liefert (Datum, Zeilennummer). Nicht lockerer als TlsRoots.ParseBundleDate: dort sperrt ein Fehler TLS."""
    head = data[:4096].decode('ascii', errors='replace')
    start = head.find(MARKER)
    end = -1 if start < 0 else head.find('\n', start)
    if end < 0:
        raise ValueError(f'Kopfzeile "{MARKER}" fehlt.')
    text = head[start + len(MARKER):end].rstrip('\r')
    parts = [part for part in text.split(' ') if part]
    try:
        if len(parts) != 6 or parts[5] != 'GMT':
            raise ValueError
        clock = parts[3].split(':')
        numbers = [parts[4], parts[2], *clock]
        if len(clock) != 3 or not all(number.isascii() and number.isdigit() for number in numbers):
            raise ValueError
        year, day, hour, minute, second = (int(number) for number in numbers)
        date = datetime(year, MONTHS.index(parts[1]) + 1, day, hour, minute, second, tzinfo=timezone.utc)
    except (ValueError, OverflowError):
        raise ValueError(f'Standdatum unlesbar: "{text.strip()}".') from None
    return date, head.count('\n', 0, start) + 1


def check(path, now, max_days):
    """Liefert (Zustand, Meldung, Zeile); Zustand ist "ok", "old" oder "invalid"."""
    try:
        date, line = parse_bundle_date(Path(path).read_bytes())
    except OSError as error:
        return 'invalid', f'Bundle kann nicht gelesen werden: {error.strerror}.', 1
    except ValueError as error:
        return 'invalid', str(error), 1
    stamp = date.strftime('%Y-%m-%d %H:%M UTC')
    age = now - date
    if age < timedelta(0):
        return 'invalid', f'Standdatum {stamp} liegt in der Zukunft; der Kernel sperrt TLS vor diesem Zeitpunkt.', line
    if age.days > max_days:
        return ('old', f'Wurzelbundle vom {stamp} ist {age.days} Tage alt (Grenze {max_days} Tage). Neueren Stand prüfen; '
                'die Aktualisierung braucht die Freigabe eines Projektbenutzers (docs/regeln/VERSION.md).', line)
    return 'ok', f'Wurzelbundle vom {stamp} ist {age.days} Tage alt (Grenze {max_days} Tage).', line


def parse_now(text):
    value = datetime.fromisoformat(text)
    return value.replace(tzinfo=timezone.utc) if value.tzinfo is None else value


def main(arguments):
    parser = argparse.ArgumentParser(description=__doc__.splitlines()[0])
    parser.add_argument('--bundle', default=str(ROOT / BUNDLE))
    parser.add_argument('--max-days', type=int, default=MAX_DAYS)
    parser.add_argument('--now', type=parse_now, help='Prüfzeitpunkt (ISO 8601, ohne Zone UTC) für Nachweise und Tests')
    parser.add_argument('--fail-on', choices=('never', 'invalid', 'any'), default='never',
                        help='invalid: fehlendes, unlesbares oder zukünftiges Datum; any: zusätzlich zu altes Bundle')
    options = parser.parse_args(arguments)

    state, message, line = check(options.bundle, options.now or datetime.now(timezone.utc), options.max_days)
    failed = state != 'ok' and (options.fail_on == 'any' or (options.fail_on == 'invalid' and state == 'invalid'))
    if state == 'ok':
        print(message)
    else:
        level = 'error' if failed else 'warning'
        # Annotationen brauchen den Pfad relativ zum Repository, sonst haengen sie an keiner Datei.
        path = Path(options.bundle).resolve()
        name = path.relative_to(ROOT).as_posix() if path.is_relative_to(ROOT) else path.name
        escaped = message.replace('%', '%25').replace('\r', '%0D').replace('\n', '%0A')
        print(f'::{level} file={name},line={line},title=TLS-Wurzelbundle::{escaped}')
    summary = os.environ.get('GITHUB_STEP_SUMMARY')
    if summary:
        with open(summary, 'a', encoding='utf-8') as stream:
            stream.write(f'**TLS-Wurzelbundle ({state}):** {message}\n')
    return 1 if failed else 0


if __name__ == '__main__':
    # Die Meldungen enthalten Umlaute; eine C- oder cp1252-Konsole darf daran nicht scheitern.
    sys.stdout.reconfigure(encoding='utf-8')
    sys.exit(main(sys.argv[1:]))
