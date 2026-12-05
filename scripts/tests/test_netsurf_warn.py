"""Prueft pkgs/netsurf/zehos_warn.h (Warnseiten und Bestaetigung des nativen NetSurf, #836) auf dem Host mit gcc."""
from pathlib import Path
import shutil
import subprocess
import tempfile
import unittest

RECIPE = Path(__file__).resolve().parents[2] / "pkgs/netsurf"

CASE = r'''
#include <assert.h>
#include "zehos_warn.h"

int main(void)
{
	size_t len = 0;
	const char *error = NULL;
	const char *url = "http://10.0.2.2:80/ziel?a=1&b=\"2\"";

	/* Weiterleitung: Link statt Formular, Ziel maskiert, kein Eintrag in der Tabelle gewarnter Ziele. */
	char *page = warn_downgrade_page(url, &len);
	assert(page != NULL && len == strlen(page));
	assert(strstr(page, "Unsichere Weiterleitung") && strstr(page, "<a href=\"http://10.0.2.2:80/ziel?a=1&amp;b=&quot;2&quot;\">"));
	assert(!strstr(page, "<form") && !strstr(page, "\"2\""));
	assert(!warned_contains(url));
	free(page);

	/* POST: Der Rumpf steht nie in der Seite, nur das Einmaltoken; die Bestaetigung gibt ihn genau einmal heraus. */
	page = warn_form_page(url, "geheim=1", &len, &error);
	assert(page != NULL && error == NULL && strstr(page, "<form method=\"post\"") && !strstr(page, "geheim"));
	assert(strstr(page, pending.token) && strlen(pending.token) == 2 * CONFIRM_TOKEN_BYTES);
	assert(warned_contains(url));
	char post[128];
	snprintf(post, sizeof post, CONFIRM_FIELD "=%s", pending.token);
	free(page);
	assert(warn_confirm_take(post, "http://10.0.2.2:80/anders", true, &error) == NULL && error != NULL);
	assert(pending.body == NULL); /* falsches Ziel verbraucht das Token */
	page = warn_form_page(url, "geheim=1", &len, &error);
	snprintf(post, sizeof post, CONFIRM_FIELD "=%s", pending.token);
	free(page);
	error = NULL;
	assert(warn_confirm_take(post, url, false, &error) == NULL && error != NULL); /* nicht vom Benutzer ausgeloest */
	page = warn_form_page(url, "geheim=1", &len, &error);
	snprintf(post, sizeof post, CONFIRM_FIELD "=%s", pending.token);
	free(page);
	error = NULL;
	char *body = warn_confirm_take(post, url, true, &error);
	assert(body != NULL && error == NULL && strcmp(body, "geheim=1") == 0);
	free(body);
	assert(warn_confirm_take(post, url, true, &error) == NULL); /* Einmaltoken */

	/* Abgelaufen: pending_expire verwirft den gehaltenen POST. */
	page = warn_form_page(url, "geheim=1", &len, &error);
	free(page);
	pending.created -= CONFIRM_MAX_AGE_MS + 1;
	pending_expire();
	assert(pending.body == NULL);

	/* Ohne gehaltenen POST (etwa abgelaufen oder nie gewarnt) liefert die Bestaetigung nichts und bricht nichts ab. */
	error = NULL;
	assert(warn_confirm_take(post, url, true, &error) == NULL && error != NULL && pending.body == NULL);

	/* GET-Formular: Link, nichts gehalten. */
	page = warn_form_page("http://10.0.2.2/g?x=1", NULL, &len, &error);
	assert(page != NULL && strstr(page, "<a href=") && !strstr(page, "<form") && pending.body == NULL);
	free(page);
	puts("ok");
	return 0;
}
'''


class WarnHeaderTests(unittest.TestCase):
    @unittest.skipUnless(shutil.which("gcc"), "gcc fehlt")
    def test_header(self):
        with tempfile.TemporaryDirectory() as tmp:
            source = Path(tmp) / "case.c"
            source.write_text(CASE, encoding="utf-8")
            binary = Path(tmp) / "case"
            subprocess.run(["gcc", "-std=gnu11", "-Wall", "-Wextra", "-Werror", "-I", str(RECIPE), str(source), "-o", str(binary)],
                           check=True)
            result = subprocess.run([str(binary)], capture_output=True, text=True, check=True)
            self.assertEqual(result.stdout.strip(), "ok")


if __name__ == "__main__":
    unittest.main()
