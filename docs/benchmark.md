# Démarrage de router.exe

Mesuré le 2026-11-30 avec `build\benchmark.ps1 -Iterations 40 -Warmup 3`.
Machine : 13th Gen Intel(R) Core(TM) i5-1335U, Microsoft Windows NT 10.0.26200.0, SDK .NET 10.0.404, cible net8.0-windows win-x64.

Temps mur de `router.exe --test <url>` : de `Process.Start` à la fin du processus, sortie redirigée.
Même travail qu'un clic (config, chaîne des parents, règles) sans lancer Chrome ni écrire le log.
Ces temps incluent la création du processus par Windows, la même pour toutes les variantes.

| Variante | Taille Mo | Min ms | Médiane ms | P90 ms | Moyenne ms |
|---|---|---|---|---|---|
| single | 64,4 | 73,2 | 81,2 | 84,6 | 81,1 |
| single-r2r | 73,2 | 71,1 | 77,4 | 83,5 | 78,2 |
| single-r2r-trim | 16,5 | 56,7 | 63,1 | 67,3 | 63,6 |
| aot | 3,0 | 27,0 | 31,6 | 35,4 | 32,0 |
