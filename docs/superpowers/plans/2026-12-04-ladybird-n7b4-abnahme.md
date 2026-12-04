# Ladybird N7-B4: Bau und Gastprüfung

Stand 4. Dezember 2026. B4 ergänzt die Tableiste P2 des [Oberflächenplans](2026-12-02-ladybird-n7b-oberflaeche.md). PR #850 enthält den Prüfplan für B4 bis B6.

## Bau und Identität

- Browserbranch `task/lb-n7-b4-tabs`, Kopf `e241f1f278cd0d6564292cac96c8a1a49d1030c0`, Ladybird `6fba5b78a1043fe93b3451204e04dcc0e3bd983a`.
- Nativer Offline-Bau mit `N6_WITH_ZEHOS_FRONTEND=1`, `ZEHOS_JS_JIT=0` und Gold. Alle Rezeptziele gebaut, Bauende Exit 0. Das lokale Testrepo enthält Ladybird `0.0.0-r1` und ist mit einem separaten Testschlüssel signiert.
- Gast-ISO aus `1a4bd2c61359831a0ab1c2b87f91c98d36500c66`, Bootversion `0.7.85+1a4bd2c613`, Cosmos `3.0.97-zehos.6-smp.19` aus `156842c8af0de83a983468f5a4a2aef10859176b`. Die späteren Browserkorrekturen betreffen ausschließlich den Paketpatch. ISO-Bau 0 Warnungen, 0 Fehler.

| Artefakt | SHA-256 |
| --- | --- |
| ISO | `26cbcc181510e4a9530c13445fe212093ccce167cf88479898e412f50fb08750` |
| B4-Katalog | `8920bae8f3240c12bbaca978d4e80ba05ed0c47b4a7daa994a69a2466bf02e8a` |
| `ladybird-zehos`, paketiert | `a0a0aa90a3e378a0846376c448d6c51e4c7a436912ee34ffba1be0d2fae3fdb3` |
| Linux-Referenz `static.png` | `05e392385ccff3d07b6a5c5edec45fd4a7737d9c77b7cc9138dad483dc61d789` |

## Prüfungen

Die C++-Hostsuite `pkgs/ladybird/tests/chrome-draw/run-host.sh` lief vollständig im vorhandenen Buildercontainer durch. Aus `python3 -m unittest discover -s scripts/tests -p 'test_ladybird*.py'` kamen 43 bestandene Tests und ein Skip.

Der Gast nutzt QEMU 10.0.13 und 2048 MiB RAM. Der Fenstervergleich für P2 prüft 798 × 435 Seitenpixel in einem Bild von 798 × 519 Pixeln. Jede Matrixzelle installiert das signierte Testrepo in ein neues Datenimage.

Mit dem B4-Paket `e241f1f2` bestanden in KVM bei vier vCPUs 3/3 Starts mit jeweils 0/347.130 abweichenden Seitenpixeln und 0,61 s Schließzeit. Jeder Lauf prüfte Plus bei offener Adresszeile, Strg+T, Strg+Bild↑/↓, den Tabwechsel per Klick sowie Schließen per X und Strg+W anhand der aktiven Markierung. Die gespeicherten Zustandsbilder belegen im ersten Lauf zusätzlich die Tabanzahlen 1 → 2 → 3 → 2 → 1. Die abschließende KVM-Fensterprobe mit einer vCPU bestand 1/1 mit 0/347.130 und 1,01 s.

TCG mit einer vCPU bestand mit `e241f1f2` 1/1 bei 0/347.130. Das geordnete Schließen endete mit Exit 0 nach 2,52 Hostsekunden und 200 Gastticks zwischen `LINUXRUN WINDOW CLOSED` und `LINUXRUN END` bei 100 Ticks Messauflösung. Damit lag der Lauf auch innerhalb der ursprünglichen Hostfrist. Zwei Prüfaufrufe der letzten Fassung brachen wegen eines fehlenden Imports im lokalen Prüfskript vor dem Gaststart ab. Die Wiederholungen mit korrigiertem Prüfskript lieferten die Ergebnisse für eine vCPU.

Die vorläufige Browserfassung bestand KVM bei vier vCPUs 3/3 mit jeweils 0/347.130 abweichenden Seitenpixeln und 0,51 s Schließzeit. Bei einer vCPU bestand die Wiederholung ebenfalls mit 0/347.130 und 1,11 s. Der erste Lauf vor den Eingabekorrekturen hatte ein geordnetes Gastende mit Exit 0 und überschritt die KVM-Hostfrist mit 5,04 s. Bei TCG mit einer vCPU erreichte die vorläufige Fassung den Bildvergleich und `LINUXRUN WINDOW CLOSED`. Das Testskript brach nach fünf Hostsekunden ohne protokolliertes Prozessende ab.

## Zusatzlauf mit sechs GiB Gast-RAM

KVM mit vier vCPUs, Diagnose-ISO mit `ZehOSLinuxKillProbe=true` und SHA-256 `13b628dff323a354af6895c4904a70fc33129af014ac954e039e1787b487f568`. Der Katalog `6e34ffb0ccc09b5a4097059f745c2e15a2a8b5238ea2907996be55af3b451bea` ergänzt zwei lokale Testseiten. Der SHA-256 des Browserprogramms stimmt mit dem B4-Paket überein.

- Ein Link mit `target=_blank` öffnete den Kind-Tab. `window.close()` schloss ihn und stellte die Elternseite wieder her. Die Gesamtausgabe enthält `B4-Kind-Fokus`, `B4-Eltern-Fokus` und `B4-Eltern-Blur`. Die zeitlich engere Auswertung während einzelner Aktionen fand die Titelmarken nicht. Die genaue Zuordnung der drei Meldungen zu den einzelnen Klicks bleibt offen.
- Acht Tabs, Auswahl per Pfeiltasten und Enter im Überlaufmenü sowie die Abweisung des neunten Tabs bestanden. Der Browser schloss anschließend geordnet in 1,11 s. Der Lauf bestätigt die Grenze für diese Testseiten.
- `lbprobe pss` misst aus `smaps_rollup` insgesamt 166.948 KiB bei einem Tab und 271.933 KiB bei drei Tabs. Der Zuwachs beträgt 104.985 KiB. WebContent stellte davon 102.719 KiB. Die Messung umfasst die lokale Elternseite und zwei Standard-Startseiten und hängt von deren Inhalt ab.
- VMware und der gezielte Ausfall eines einzelnen WebContent-Prozesses bei mehreren Tabs sind offen. Die vorhandene Shellprobe `lbprobe kill <Name>` wählt die Prozesse nach Programmdatei und kann diesen Einzelfall nicht unterscheiden.

## Bekannte Grenze beim Größenwechsel

Der Worker verwirft neue Mausdrücke, während er auf einen Frame in der Zielgröße wartet, und beim ersten Poll danach. Die Kernel-Funktion `NativeWindowApp.Present` akzeptiert das Bild, während `NativeWindowApp.Draw` die Eingabegeometrie erst beim Zeichnen umstellt. Dazwischen kann ein verspäteter Klick noch Koordinaten des alten Frames tragen. Bei acht Tabs und einem Wechsel von 800 auf 400 Pixel kann das sichtbare X in Slot 3 deshalb einen anderen Tab treffen. Der Lead hat die Bestätigung der tatsächlich gezeichneten Geometrie einem eigenen Kernel-Block auf `task/lb-n7-frame` zugewiesen.
