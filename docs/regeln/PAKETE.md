# Apps und Pakete

Ausgelagert aus `AGENTS.md`, damit nicht jede Sitzung diese Regeln mitlädt. Sie gelten unverändert; bei Widerspruch gilt `AGENTS.md`.
Seit N5-K Stufe 2 (#867) gibt es keine Wasm-Laufzeit mehr; Apps sind native Pakete (Format 2, `docs/PACKAGE_FORMAT.md`), die im Ring 3 laufen (`docs/LINUX_ABI.md`).

- Neue Apps sind Pakete, keine Kernelbestandteile. Für eine App keinen Kernelbuild und keine appbezogenen Buildflags einführen; fehlende Fähigkeiten als allgemeinen Systemaufruf oder als allgemeines Gerät ergänzen (`docs/LINUX_ABI.md`).
- Die Fähigkeiten und Grenzen in `docs/LINUX_ABI.md` und `docs/PACKAGE_FORMAT.md` sind der Vertrag mit App-Entwicklern. Neue Systemaufrufe, Rechte (`capability`) oder Limits dort nachtragen.
- Systemaufrufe prüfen jeden Zeiger aus dem Ring 3 und jede Länge überlaufsicher.
- Apps erhalten keine Kernelobjekte, nur Zahlen, Kopien und prozessgebundene Deskriptoren. Die Paketwurzel ist schreibgeschützt; mehr Dateizugriff nur über die Rechte im Manifest (`capability`).
- Den privaten Herausgeberschlüssel nie ins Repository, in Logs, Testfixtures oder auf den Server legen. Tests verwenden eigene Testschlüssel und `-p:ZehOSPackageKeyPath`/`-p:ZehOSPackageTestCaPath`; diese gehören nie in normale Builds.
- Im Branch `packages` veröffentlichte Versionen sind unveränderlich. Änderungen brauchen eine neue Version und eine höhere Katalog-Generation. Änderungen am Branch `packages` laufen nur per Pull Request (Branchregel); der Merge veröffentlicht sofort und erfolgt nur auf ausdrücklichen Auftrag.
- Lizenzen der Paketinhalte beachten: Lizenztexte ins Paket legen, bei GPL die Quellen öffentlich erreichbar halten. GPL-Code nicht in den Kernel übernehmen.
