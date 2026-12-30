# V4 - changements

- Conservation du pipeline V2 : Channel + workers + déduplication + scan de rattrapage.
- Accueil : récapitulatif/alertes après Scan/Rename et démarrage/arrêt Watch.
- Logs : sélection du fichier log à visualiser, option Tous les logs, filtres conservés.
- Notifications SMTP configurables : activation, opérations, serveur, port, TLS, authentification, expéditeur, destinataires, préfixe objet et nombre maximal de chemins.
- Mot de passe SMTP protégé par DPAPI CurrentUser dans le GUI.
- Les erreurs SMTP sont journalisées et ne font pas échouer le traitement de fichiers.
- Les mails Scan/Rename incluent les résultats et les chemins des fichiers candidats/traités, dans la limite configurée.
- Watch : mail de démarrage, d'arrêt normal et d'erreur selon configuration.
