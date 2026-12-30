# Déploiement de test

1. Sur le poste de build Windows avec SDK .NET 8 :
   `.\scripts\publish-self-contained.ps1`
2. Copier `dist\win-x64` sur le poste utilisateur.
3. Lancer `FileDateRenamer.Admin.exe`.
4. Configurer les dossiers et une date de protection si nécessaire.
5. Sauvegarder.
6. Commencer par Scan, contrôler les logs, puis Rename, puis Watch.

## Test performance conseillé
Même jeu de fichiers :
- WorkerCount = 1
- WorkerCount = 2
- WorkerCount = 4
- WorkerCount = 8

Le gain le plus visible doit apparaître sur `rename` lorsque plusieurs fichiers sont disponibles.

## V4 — SMTP
- Configurer SMTP dans l'onglet Configuration.
- Saisir le mot de passe puis utiliser « Tester l'envoi SMTP ».
- Le mot de passe est protégé par DPAPI Windows pour l'utilisateur courant.
- Pour un compte de service Windows différent, la configuration SMTP doit être saisie sous ce compte.
- Un échec d'envoi ne fait pas échouer l'opération de renommage.
