/*
 * Warnseiten des nativen NetSurf (#836), ohne NetSurf-Abhängigkeit, damit scripts/tests/test_netsurf_warn.py sie auf dem
 * Host prüft. build.sh kopiert die Datei neben content/fetchers/curl.c; netsurf-zehos-https-warnung.patch bindet sie ein.
 * Seiten und Bestätigung entsprechen experiments/NetSurf.Wasi/frontend/fetch_http.c (die dortigen Funktionen sind static
 * im Fetcher und nicht teilbar, ohne die Wasm-Fassung zu ändern); die Tabelle gewarnter Ziele ist dieselbe Datei.
 */
#ifndef ZEHOS_WARN_H
#define ZEHOS_WARN_H

#include <stdbool.h>
#include <stdint.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <time.h>
#include <unistd.h>

#include "warned_targets.h"

/* Bestätigung eines Formulars von HTTPS an HTTP: die Warnseite postet nur dieses Feld mit einem Einmaltoken. */
#define CONFIRM_FIELD "zehos_bestaetigung"
#define CONFIRM_TOKEN_BYTES 16
#define CONFIRM_MAX_AGE_MS (5u * 60u * 1000u)

/* Höchstens ein zurückgehaltener POST; die Daten bleiben im Speicher und stehen nie in der Warnseite. */
static struct {
	char *url;
	char *body;
	char token[2 * CONFIRM_TOKEN_BYTES + 1];
	uint64_t created;
} pending;

static uint64_t warn_now_ms(void)
{
	struct timespec ts;
	clock_gettime(CLOCK_MONOTONIC, &ts);
	return (uint64_t)ts.tv_sec * 1000 + (uint64_t)ts.tv_nsec / 1000000;
}

static void pending_clear(void)
{
	if (pending.body != NULL) memset(pending.body, 0, strlen(pending.body));
	free(pending.body);
	free(pending.url);
	memset(&pending, 0, sizeof(pending));
}

/* Verwirft einen zurückgehaltenen POST, sobald er abgelaufen ist, statt bis zum nächsten Formular zu warten. */
static void pending_expire(void)
{
	if (pending.body != NULL && warn_now_ms() - pending.created > CONFIRM_MAX_AGE_MS) pending_clear();
}

/* Zeitkonstant über den Inhalt, damit die Laufzeit nichts über das Token verrät; die Länge ist kein Geheimnis. */
static bool token_equal(const char *a, const char *b)
{
	size_t len = strlen(b);
	if (strlen(a) != len) return false;
	unsigned char diff = 0;
	for (size_t i = 0; i < len; i++) diff |= (unsigned char)(a[i] ^ b[i]);
	return diff == 0;
}

/* Hängt text HTML-maskiert an out an; Rückgabe false, wenn cap nicht reicht. */
static bool append_escaped(char *out, size_t cap, size_t *used, const char *text)
{
	for (; *text != '\0'; text++) {
		const char *piece;
		char single[2] = { *text, '\0' };
		switch (*text) {
		case '&': piece = "&amp;"; break;
		case '<': piece = "&lt;"; break;
		case '>': piece = "&gt;"; break;
		case '"': piece = "&quot;"; break;
		case '\'': piece = "&#39;"; break;
		default: piece = single; break;
		}
		size_t len = strlen(piece);
		if (len >= cap - *used) return false;
		memcpy(out + *used, piece, len);
		*used += len;
	}
	out[*used] = '\0';
	return true;
}

static bool append_raw(char *out, size_t cap, size_t *used, const char *text)
{
	size_t len = strlen(text);
	if (len >= cap - *used) return false;
	memcpy(out + *used, text, len);
	*used += len;
	out[*used] = '\0';
	return true;
}

/* Baut eine lokale Warnseite. url_s ist Fremdeingabe und wird maskiert. Mit token entsteht ein POST-Formular,
 * das nur das Token an url_s schickt, sonst ein Link. Rückgabe NULL bei Speichermangel. */
static char *warning_page(const char *title, const char *text, const char *url_s, const char *button,
	const char *token, size_t *len)
{
	// Maskieren vergrößert höchstens auf das Sechsfache (&quot;); die URL steht zweimal in der Seite.
	size_t cap = 1024 + 6 * (2 * strlen(title) + strlen(text) + strlen(button) + 2 * strlen(url_s)
		+ (token != NULL ? strlen(token) : 0));
	char *page = malloc(cap);
	size_t used = 0;
	if (page == NULL) return NULL;
	bool ok = append_raw(page, cap, &used, "<!DOCTYPE html><html><head><meta charset=\"utf-8\"><title>")
		&& append_escaped(page, cap, &used, title)
		// Eigenes Favicon, sonst lädt NetSurf /favicon.ico vom Ziel und sendet die Seiten-URL samt GET-Feldern als Referer.
		&& append_raw(page, cap, &used, "</title><link rel=\"icon\" href=\"resource:favicon.ico\">"
			"<style>body{background:#fff0d8}</style></head><body><h1>")
		&& append_escaped(page, cap, &used, title) && append_raw(page, cap, &used, "</h1><p>")
		&& append_escaped(page, cap, &used, text) && append_raw(page, cap, &used, "</p><p>")
		&& append_escaped(page, cap, &used, url_s) && append_raw(page, cap, &used, "</p>");
	if (ok && token != NULL) {
		ok = append_raw(page, cap, &used, "<form method=\"post\" action=\"") && append_escaped(page, cap, &used, url_s)
			&& append_raw(page, cap, &used, "\"><input type=\"hidden\" name=\"" CONFIRM_FIELD "\" value=\"")
			&& append_escaped(page, cap, &used, token) && append_raw(page, cap, &used, "\"><input type=\"submit\" value=\"")
			&& append_escaped(page, cap, &used, button) && append_raw(page, cap, &used, "\"></form>");
	} else if (ok) {
		ok = append_raw(page, cap, &used, "<p><a href=\"") && append_escaped(page, cap, &used, url_s)
			&& append_raw(page, cap, &used, "\">") && append_escaped(page, cap, &used, button)
			&& append_raw(page, cap, &used, "</a></p>");
	}
	ok = ok && append_raw(page, cap, &used, "</body></html>");
	if (!ok) {
		free(page);
		return NULL;
	}
	*len = used;
	return page;
}

/* Warnseite für eine Weiterleitung von HTTPS auf http://url_s; erst ein Klick lädt das unverschlüsselte Ziel. */
static char *warn_downgrade_page(const char *url_s, size_t *len)
{
	return warning_page("Unsichere Weiterleitung",
		"Diese sichere Seite leitet auf eine unverschlüsselte HTTP-Adresse weiter:", url_s, "Trotzdem fortfahren",
		NULL, len);
}

/* Warnseite für ein Formular von HTTPS an http://url_s. Mit post (urlencodierter Rumpf) wird der POST zurückgehalten
 * und die Seite trägt das Einmaltoken; ohne post (GET-Formular, erneuter Abruf) ist es ein Link. Bei Rückgabe NULL
 * erklärt *error den Grund, und es bleibt nichts zurückgehalten. */
static char *warn_form_page(const char *url_s, const char *post, size_t *len, const char **error)
{
	static const char text[] = "Dieses Formular einer sicheren Seite wird unverschlüsselt gesendet an:";
	char *page = NULL;
	// Vor der Warnseite eintragen, damit auch "Erneut versuchen" nach Speichermangel wieder warnt.
	warned_add(url_s);
	if (post == NULL) {
		// Der Klick auf den Link ist eine neue Navigation ohne Formularmarke und mit der data:-Seite als Referer
		// (kein HTTPS), deshalb lädt er das Ziel genau einmal.
		page = warning_page("Unverschlüsselter Versand", text, url_s, "Trotzdem senden", NULL, len);
	} else {
		unsigned char random[CONFIRM_TOKEN_BYTES];
		if (getentropy(random, sizeof(random)) != 0) {
			*error = "Ohne sicheren Zufall kann das Formular nicht bestätigt werden.";
			return NULL;
		}
		pending_clear();
		for (size_t i = 0; i < sizeof(random); i++) sprintf(pending.token + 2 * i, "%02x", random[i]);
		pending.url = strdup(url_s);
		pending.body = strdup(post);
		pending.created = warn_now_ms();
		if (pending.url != NULL && pending.body != NULL)
			page = warning_page("Unverschlüsselter Versand", text, url_s, "Trotzdem senden", pending.token, len);
		if (page == NULL) pending_clear();
	}
	if (page == NULL) *error = "Zu wenig Speicher.";
	return page;
}

/* Bestätigung von der Warnseite: Der zurückgehaltene POST kommt nur heraus, wenn Token, Ziel und Alter passen;
 * der Aufrufer gibt ihn frei. Sonst NULL und *error. Das Token ist danach in jedem Fall verbraucht. */
static char *warn_confirm_take(const char *post, const char *url_s, bool verifiable, const char **error)
{
	char *body = NULL;
	if (verifiable && pending.body != NULL && strcmp(pending.url, url_s) == 0
		&& token_equal(post + sizeof(CONFIRM_FIELD), pending.token)) {
		body = pending.body;
		pending.body = NULL;
	} else {
		*error = "Die Bestätigung ist ungültig oder abgelaufen; das Formular wurde nicht gesendet.";
	}
	pending_clear();
	return body;
}

#endif
