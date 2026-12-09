/* N5-Versuch: Cosmos liefert RhGetCurrentThunkContext nicht. ZstdSharp legt offene statische Delegates an (Kompressor-Seite),
   ILC erzeugt dafuer Stubs, die das Symbol brauchen. Der Dekompressor ruft sie nie; das Symbol muss nur linken. */
void *RhGetCurrentThunkContext(void) { return (void *)0; }
