# launchSettings — contenu cible par projet

Chaque fichier remplace `Properties/launchSettings.json` du projet du même nom.

| Projet | Changement |
|---|---|
| Styx.Front.WebApi | `environmentVariables` sur les 3 profils (déjà fait localement) |
| Styx.Application.HpcLite.Agent | un seul profil ; suppression de `iisSettings`, du profil IIS Express et de Swagger (l'agent est un service Kestrel). `applicationUrl` aligné sur le port réel (`Kestrel:Endpoints`, 5200) |
| Styx.Application.HpcLite.Scheduler | `applicationUrl` aligné sur le port réel (`Kestrel:Endpoints`, 5100) au lieu de 54582/54583, que Kestrel ignore |
| Styx.Application.HpcLite.Runner | `environmentVariables` ajouté ; `commandLineArgs` inchangé (sujet à part : valeur propre à chaque debug) |
| Styx.Application.TaskFlow.Runner | fichier à créer |
| Styx.Application.TaskFlow.Server | fichier supprimé (projet jamais lancé seul) |

Le `applicationUrl` d'un projet dont l'`appsettings.json` définit `Kestrel:Endpoints` ne choisit pas le port d'écoute (Kestrel l'emporte) ; il sert seulement à VS pour ouvrir le navigateur. On l'aligne donc sur le vrai port.
