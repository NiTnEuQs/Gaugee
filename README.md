# Gaugee

Batterie des périphériques, volume du son, utilisation des abonnements IA et agents Claude Code au travail, toujours visibles. Pour Windows 11 et macOS 13 ou plus. Anciennement Pereeph.

## Installer

- **Windows** (64 bits) : `Gaugee-Setup-<version>.exe`, .NET inclus, sans droits administrateur. Il remplace Pereeph et reprend ses réglages.
- **macOS** (Apple Silicon et Intel) : ouvrir `Gaugee-<version>.dmg` et glisser Gaugee dans Applications. L'app n'est pas validée par Apple : au premier lancement, aller dans Réglages Système → Confidentialité et sécurité → « Ouvrir quand même ».

## Utiliser

- **Icône de la zone de notification** (barre des menus sur Mac) : clic = volet ; double-clic = fenêtre, sous Windows. Fermer la fenêtre laisse l'app active ; « Quitter » est dans le volet.
- **Trier** : glisser une ligne dans la fenêtre (ou Ctrl + flèche haut/bas sous Windows) ; l'ordre vaut aussi pour le volet et l'indicateur.
- **Indicateur** : le glisser à la souris pour le placer sur n'importe quel écran ; près d'un bord, il s'y colle en gardant la marge réglée dans la fenêtre (8 px par défaut). Double-clic = fenêtre. Le nom des appareils y suit leur icône ; la fenêtre règle sa longueur maximale (100 px par défaut, au-delà il finit par « … ») ou le masque. Il retient les clics quand la souris le survole.
- **Abonnements** : part déjà utilisée de Claude (`claude`), ChatGPT (`codex`), Grok (`grok`) et Muse Code (`muse`), relue toutes les 5 minutes et à l'ouverture de la fenêtre. « Se connecter » installe si besoin l'outil officiel (après accord), puis ouvre la page de connexion dans le navigateur. Gaugee interroge seulement ces outils ; il ne lit ni mot de passe ni jeton. La lecture de Claude passe par une fonction qu'Anthropic déclare expérimentale (`get_usage`) : elle peut changer. Gemini, Cursor et Grok Bot n'ont pas d'outil équivalent.
- **Agents IA** : chaque agent Claude Code au travail sur cet ordinateur a sa ligne dans le volet et son nom dans l'indicateur (4 éléments au plus, puis « +N »). Point vert animé : au travail ; point orange fixe : il attend votre réponse ou votre autorisation. Un agent inactif n'est pas affiché. L'état est relu toutes les 5 secondes avec `claude agents --json`, prévu par Anthropic pour cet usage : aucun réglage de Claude Code n'est modifié. Il faut l'outil `claude` ; les agents qui tournent dans le cloud ou dans WSL ne sont pas vus.
- **Démarrage automatique** : case « Lancer au démarrage de Windows » ou « Ouvrir à la connexion » (Mac) dans la fenêtre ; l'app démarre alors dans la zone de notification.
- **Mises à jour** : Gaugee demande à GitHub, au démarrage puis toutes les 6 heures, si une version plus récente est publiée ; un bouton « Installer » apparaît alors dans la fenêtre et le volet, et « MàJ » dans l'indicateur. Avec « Installer automatiquement les mises à jour » (décoché par défaut), elle s'installe seule quand la fenêtre est fermée, puis Gaugee redémarre dans la zone de notification. Le fichier téléchargé est comparé à l'empreinte SHA-256 donnée par GitHub. Si une version ne s'installe pas, elle n'est pas retentée automatiquement.
- **Enceintes** : chaque sortie audio active a sa ligne. « Empêcher la mise en veille » y joue en continu un son inaudible (20 Hz ou, pour les petites enceintes, 19 kHz ; force réglable, 10 % par défaut) ; la case de droite affiche son volume dans l'indicateur. Clic maintenu sur la jauge puis glisser : gauche baisse, droite augmente.
- **Couleurs** : volume en bleu, gris si muet. Batterie : vert au-dessus de 50 %, orange de 21 à 50 %, rouge à 20 % et moins.

## Compiler

La version se change dans `VERSION`. GitHub Actions construit et teste les deux installeurs à chaque envoi. Lancé à la main (Actions → Build → Run workflow), il prépare aussi un brouillon de publication, décrit par `RELEASE.md`. Une fois publié, il est proposé aux utilisateurs de la 1.5 et des suivantes : l'étiquette (`v1.6`) et les noms des fichiers doivent rester tels quels.

- **Windows** : `.\windows\build.ps1` (SDK .NET 10). Tests : `windows\dist\Gaugee.exe --selftest`, code de sortie 0 = OK.
- **macOS** : `./macos/build.sh` (Xcode). Tests : `Gaugee.app/Contents/MacOS/Gaugee --selftest`.

## Batteries lues

### Windows

| Appareil | Source |
|---|---|
| Bluetooth | niveau publié par Windows |
| Logitech sans fil | protocole HID++ 2.0 |
| DualSense, DualSense Edge, DualShock 4 | rapport HID de la manette |
| Manettes Flydigi (récepteur ou câble) | service de Flydigi Space Station, qui doit être installé ; niveau par paliers de 20 %, relevé quand la manette s'allume |

Les autres appareils (Razer, Corsair, manette Xbox avec adaptateur sans fil…) apparaissent sans pourcentage.

### macOS

| Appareil | Source |
|---|---|
| Bluetooth, dont AirPods et accessoires Apple | niveau publié par macOS |
| Logitech sans fil (récepteur) | protocole HID++ 2.0 |
| Manettes PlayStation, Xbox… | GameController de macOS |

La liste contient aussi les claviers, souris et manettes USB, les micros USB, les sorties audio et les écrans. Les manettes Flydigi, les webcams et les disques n'y sont pas.
