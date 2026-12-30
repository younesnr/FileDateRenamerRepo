# FileDateRenamer V4

V4 conserve le pipeline V2 (Channel + workers + déduplication + scan de rattrapage) et ajoute :
- récapitulatifs GUI après opérations et Watch ;
- sélection du fichier log à visualiser ;
- notifications SMTP configurables ;
- mot de passe SMTP protégé par DPAPI CurrentUser ;
- mail synthétique avec résultats et chemins, avec limite configurable ;
- échec SMTP non bloquant pour le traitement.

Le projet Core référence `System.Security.Cryptography.ProtectedData` 8.0.0.
