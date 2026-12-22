# CryptDrive

[日本語](../../README.md) | [English](./README.en.md) | [简体中文](./README.zh-Hans.md) | [繁體中文](./README.zh-Hant.md) | [한국어](./README.ko.md) | [Español](./README.es.md) | [Português (Brasil)](./README.pt-BR.md) | **Français** | [Deutsch](./README.de.md) | [Bahasa Indonesia](./README.id.md) | [ไทย](./README.th.md) | [Tiếng Việt](./README.vi.md)

**CryptDrive** est une application Windows 11 qui **chiffre et envoie vos fichiers directement vers Google Drive sans consommer d’espace de stockage local** (**compatible avec Cryptomator 1.7+ Vault Format 8 / `SIV_GCM`**). Glissez-déposez ou copiez/déplacez vos fichiers dans l’**explorateur dédié** — conçu avec l’apparence et les fonctions de l’Explorateur de fichiers Windows — pour un envoi direct sans consommation locale, ou utilisez l’**Explorateur de fichiers Windows** intégré lorsque vous souhaitez aussi conserver des fichiers sur votre PC tout en voyant en temps réel leur statut en ligne (cloud uniquement ☁) / hors ligne (enregistré sur le PC ✓).

<p align="center">
  <picture>
    <source media="(prefers-color-scheme: dark)" srcset="../assets/gifs/hero-vault-fr-dark.gif">
    <img src="../assets/gifs/hero-vault-fr.gif" alt="Aperçu de CryptDrive : explorateur dédié, envoi chiffré direct par glisser-déposer, intégration à l’Explorateur Windows et verrouillage en 1 clic" width="880">
  </picture>
</p>

Les noms de fichiers et leur contenu dans le coffre sont chiffrés en AES-256 sur votre PC avant tout envoi (le fichier de clé protégé par mot de passe `masterkey.cryptomator`, ainsi que les dates de modification, tailles, nombres d’éléments et le nom du dossier du coffre lui-même sont stockés non chiffrés sur Google Drive).

- **Explorateur dédié à l’apparence et aux fonctions de l’Explorateur Windows — zéro temps d’adaptation** : Retrouvez onglets, barre d’adresse, Volet de navigation, 7 modes d’affichage, sélection par cadre, renommage `F2`, recherche instantanée `Ctrl+F` (index de recherche local chiffré) et thèmes Clair/Sombre, exactement comme dans l’Explorateur de fichiers Windows.
- **Glissez-déposez ou copiez/déplacez dans l’explorateur dédié pour chiffrer et envoyer directement vers Google Drive sans consommer d’espace local** : Glissez-déposez ou copiez/collez (déplacer `Ctrl+X`→`Ctrl+V` / copier `Ctrl+C`→`Ctrl+V`) depuis l’Explorateur Windows vers l’explorateur dédié pour chiffrer noms et contenus en mémoire et les envoyer directement sur Google Drive — invisibles pour Google (protection contre les faux positifs d’analyse automatique et les suspensions de compte) et sans consommer d’espace local pour les fichiers, même lors de gros transferts depuis un disque HDD/SSD externe (de petites données de gestion comme les journaux d’opération, l’état de synchronisation et l’index de recherche sont enregistrées localement). Le déplacement et la copie dans un coffre se font entièrement dans le cloud (`0` octet téléchargé).
- **Lorsque vous voulez aussi garder des fichiers en local, utilisez simplement l’Explorateur Windows (statut en ligne / hors ligne (☁/✓) et masquage en 1 clic)** : Intégré coffre par coffre dans l’Explorateur de fichiers Windows pour conserver des fichiers sur votre PC quand vous le souhaitez. Profitez du vrai statut en ligne (cloud uniquement ☁) / hors ligne (enregistré sur le PC ✓) et du clic droit **« Libérer de l’espace »** — impossibles avec Cryptomator + Google Drive pour ordinateur —, avec déverrouillage automatique au quotidien et verrouillage avec masquage en 1 clic avant de vous absenter ou de partager votre écran (le panneau **« Activité récente »** de la zone de notification affiche également les vrais noms de fichiers déchiffrés).
- **Architecture à double montage par coffre (Lecteur USB virtuel `D:`/`Z:` à 0 octet sur SSD + Mode Standard sans pilote) et compatibilité Cryptomator** : Le **mode Standard** utilise la Cloud Files API native de Windows 11 (`cldapi.dll`) sans pilote externe, sans Google Drive pour ordinateur et sans droits administrateur. En installant séparément la bibliothèque open-source **`Dokan` Library v2**, activez le **mode Lecteur USB virtuel (`D:`–`Z:`)** hors de « Ce PC » avec **0 octet de fichiers sur le SSD local** (déchiffrement en RAM par blocs de 32 Kio pour vidéos, édition directe <= 16 MiB, envoi en flux de nouvelles copies > 16 MiB ; pour les réécritures partielles > 16 MiB, enregistrez d'abord en local puis copiez). Disponible en **12 langues** sur le Microsoft Store et compatible avec **Cryptomator 1.7+ (Vault Format 8 / `SIV_GCM`)** (`SIV_CTRMAC` non pris en charge).

OS pris en charge : **Windows 11 (64 bits)** | Cloud pris en charge : **Google Drive**.

> **Identification du produit (avis de non-affiliation)** : CryptDrive est une application Windows indépendante créée par le développeur indépendant `hinatamaxxx`. Elle n’a aucun lien avec « abylon CRYPTDRIVE » d’abylonsoft, Google LLC (Google Drive) ou Skymatic GmbH (Cryptomator).

---

## Téléchargement (Microsoft Store)

La distribution officielle s’effectue sur le **Microsoft Store** (téléchargement gratuit + achat unique intégré) : https://apps.microsoft.com/detail/9PDQ866BBNL0

- **Téléchargement gratuit + achat unique (paiement unique, sans abonnement)** : Téléchargez gratuitement et cliquez sur **« Essayer la démo »** dans l’assistant initial pour ouvrir directement le coffre de démonstration en ligne (en lecture seule), sans configuration OAuth ni connexion Google. Pour utiliser vos propres coffres, effectuez d’abord la vérification rapide de la clé OAuth avant l’achat, puis achetez la licence permanente unique dans l’application (sans abonnement mensuel) afin de vous connecter à Google, vérifier la lecture/écriture sur Google Drive et utiliser tel quel votre propre Google Drive (offre gratuite ou forfaits grande capacité tels que `Google AI Plus / Pro / Ultra`, etc.) avec toutes les fonctions débloquées et sans limite de coffres, de fichiers ou de volume.
- **Sans droits administrateur et mises à jour automatiques** : La version Microsoft Store s’installe sans privilèges administrateur et se met à jour automatiquement. Usage personnel et professionnel autorisé.
- **Configuration Google Drive API unique uniquement pour vos propres coffres** : Aucune configuration n’est nécessaire pour le coffre de démonstration. Pour vos propres coffres, créez une seule fois une clé OAuth gratuite « Application de bureau » (JSON, ~5–10 min) dans votre projet Google Cloud. Suivez le [Guide de configuration Google API](https://hinatamaxxx.github.io/CryptDrive/google-api-setup-guide.html?lang=fr) ([Markdown en japonais](../google-api-setup-guide.md)) ou collez simplement le prompt dans l’extension Chrome [Muse](https://chromewebstore.google.com/detail/muse-from-meta/jnakhhjmpmoohbjgfccbccfoifnmbdjd).

---

## Aperçus animés (GIF)

### 1. Chiffrez et envoyez vos fichiers directement vers Google Drive sans consommer d’espace local

Les fichiers sont chiffrés en mémoire et diffusés directement vers Google Drive sans créer de copie temporaire sur le stockage local. Même les gros transferts depuis un SSD ou HDD externe ne remplissent pas le lecteur C: (les journaux, l’état de synchronisation et l’index de recherche restent stockés localement).

<p align="center">
  <picture>
    <source media="(prefers-color-scheme: dark)" srcset="../assets/gifs/drag-drop-direct-fr-dark.gif">
    <img src="../assets/gifs/drag-drop-direct-fr.gif" alt="Glisser-déposer dans l’explorateur dédié pour un envoi chiffré direct sans copie temporaire locale" width="840">
  </picture>
</p>

### 2. Intégration à l’Explorateur Windows et verrouillage/masquage en 1 clic

Profitez du déverrouillage automatique au quotidien comme un disque externe, puis verrouillez en 1 clic avant un partage d’écran ou une absence pour masquer immédiatement le coffre dans l’Explorateur.

<p align="center">
  <picture>
    <source media="(prefers-color-scheme: dark)" srcset="../assets/gifs/lock-and-tray-fr-dark.gif">
    <img src="../assets/gifs/lock-and-tray-fr.gif" alt="Intégration à l’Explorateur Windows et démonstration du verrouillage et masquage en 1 clic" width="840">
  </picture>
</p>

### 3. Chiffrement local AES-256 automatique des noms (`.c9r`) et du contenu

Avant l’envoi, CryptDrive chiffre automatiquement sur votre PC les noms de fichiers (AES-SIV) et leur contenu (AES-256-GCM par blocs de 32 Kio). Grâce à la compatibilité Cryptomator Vault Format 8, vous pouvez aussi ouvrir ce coffre sur smartphone.

<p align="center">
  <picture>
    <source media="(prefers-color-scheme: dark)" srcset="../assets/gifs/cipher-transform-fr-dark.gif">
    <img src="../assets/gifs/cipher-transform-fr.gif" alt="Conversion locale des noms et contenus en texte chiffré .c9r avant enregistrement sur Google Drive" width="840">
  </picture>
</p>

### 4. Bascule instantanée de thème Clair / Sombre (interface native en 12 langues)

Depuis **Général → Apparence (thème)**, passez instantanément du thème Clair au thème Sombre en un clic sur toutes les fenêtres ouvertes et le panneau de la zone de notification.

<p align="center">
  <img src="../assets/gifs/theme-dark-light-fr.gif" alt="Bascule en un clic entre le mode clair et le mode sombre dans les paramètres" width="840">
</p>

---

## Site officiel et documentation

- **Site officiel (présentation, comparatif, FAQ)** : https://hinatamaxxx.github.io/CryptDrive/?lang=fr
- **Guide de configuration Google Drive API (~5–10 min, illustré)** : [Version web](https://hinatamaxxx.github.io/CryptDrive/google-api-setup-guide.html?lang=fr) / [Markdown (japonais)](../google-api-setup-guide.md)
- **Guides pratiques et articles (8 articles)** : [Index des guides](https://hinatamaxxx.github.io/CryptDrive/guides/?lang=fr)
  - [Monter Google Drive chiffré en lecteur USB virtuel (D:/Z:) à 0 octet sur SSD sous Windows 11](https://hinatamaxxx.github.io/CryptDrive/guides/google-drive-virtual-usb-drive-zero-ssd.html?lang=fr)
  - [Workflow de coffre chiffré pour libérer un SSD rempli d’images d’IA, de vidéos et de photos](https://hinatamaxxx.github.io/CryptDrive/guides/private-vault-for-creators-and-ai.html?lang=fr)
  - [Comment stocker ses données personnelles sensibles et fichiers privés chiffrés sur Google Drive | Libérer de l'espace local en masquant les noms de fichiers](https://hinatamaxxx.github.io/CryptDrive/guides/private-backup-for-sensitive-files.html?lang=fr)
  - [Comment masquer des dossiers privés avant un partage d’écran ou une absence | Coffre verrouillable en 1 clic](https://hinatamaxxx.github.io/CryptDrive/guides/hide-private-folders-screen-share-shared-pc.html?lang=fr)
  - [Comment chiffrer Google Drive sur Windows 11 | Guide pratique du chiffrement côté client](https://hinatamaxxx.github.io/CryptDrive/guides/google-drive-encryption-windows.html?lang=fr)
  - [Peut-on protéger un dossier Google Drive par mot de passe ? Limites officielles et solutions sûres](https://hinatamaxxx.github.io/CryptDrive/guides/google-drive-password-folder.html?lang=fr)
  - [Utiliser des coffres Cryptomator sous Windows sans WinFsp ni appli de synchronisation | Windows Cloud Files API directe](https://hinatamaxxx.github.io/CryptDrive/guides/cryptomator-windows-without-winfsp.html?lang=fr)
  - [Comparatif des logiciels de chiffrement Google Drive pour Windows | CryptDrive, Cryptomator, VeraCrypt et OneDrive Vault](https://hinatamaxxx.github.io/CryptDrive/guides/cloud-encryption-software-comparison.html?lang=fr)
- **Assistance et dépannage** : https://hinatamaxxx.github.io/CryptDrive/support.html?lang=fr
- **Formulaire de contact et suggestions** : https://hinatamaxxx.github.io/CryptDrive/contact.html?lang=fr
- **Politique de confidentialité** : [Politique de confidentialité (web)](https://hinatamaxxx.github.io/CryptDrive/privacy.html?lang=fr) / [docs/privacy.html](../privacy.html)
- **Architecture technique** : [docs/architecture.md](../architecture.md)
- **Guide d’installation pour agents IA** : [AGENTS.md](../../AGENTS.md)

---

## Démarrage rapide (4 étapes)

1. **Préparez votre clé de connexion Google (JSON) (première fois uniquement, gratuit, ~5–10 min)**
   Créez une clé OAuth de type « Application de bureau » dans votre projet Google Cloud. Suivez le [Guide de configuration Google API](https://hinatamaxxx.github.io/CryptDrive/google-api-setup-guide.html?lang=fr) ([Markdown](../google-api-setup-guide.md)) ou collez le prompt dans l’extension Chrome [Muse](https://chromewebstore.google.com/detail/muse-from-meta/jnakhhjmpmoohbjgfccbccfoifnmbdjd).
2. **Connectez-vous à Google Drive**
   Ouvrez l’assistant depuis **« Ouvrir le guide de connexion Google Drive… »** (ou **« Compte »** dans les Paramètres), sélectionnez le JSON téléchargé (ou cliquez sur **« Saisir l’ID manuellement »** pour entrer l’ID client et le secret) puis cliquez sur **« Enregistrer et vérifier la clé »** / **« Enregistrer et se connecter à Google »**. Lors de la connexion, un guide modal multilingue en 3 étapes s’affiche ; quand le navigateur (synchronisé avec la langue de CryptDrive) indique « Google n’a pas validé cette application », choisissez **Paramètres avancés** → **Accéder à (nom de l’appli)** → **cochez l’autorisation Google Drive et cliquez sur Continuer**. Vous pouvez ajouter d’autres comptes via **« + Ajouter un compte Google… »** sur le même écran et rester connecté simultanément à plusieurs comptes.
3. **Préparez un coffre**
   - **Créer un coffre** : Cliquez sur **« Créer un nouveau coffre »** en haut à droite en 3 étapes : (1) Nom → (2) Emplacement (`/My Drive/CryptDrive` par défaut) → (3) Mot de passe (8 caractères min.). Conservez précieusement la **clé de récupération** affichée juste après la création.
   - **Importer un coffre existant sur Google Drive** : Cliquez sur **« Importer un coffre existant »** → **« Rechercher des coffres dans Google Drive »** pour détecter directement vos coffres Cryptomator.
   - **Migrer un coffre Cryptomator local** : Utilisez **« Migrer un coffre de ce PC vers Google Drive »** pour l’envoyer tel quel chiffré (le coffre local d’origine n’est pas supprimé).
   - *Conseil* : Nous recommandons de **créer un seul coffre et d’y organiser des sous-dossiers comme sur un disque D:** afin de ne gérer qu’un seul mot de passe.
4. **Déverrouillez et ouvrez**
   Cliquez sur **« Déverrouiller »** sur la carte du coffre, saisissez votre mot de passe puis cliquez sur **« Ouvrir dans CryptDrive »**.

---

## Interface de l’application

<table>
  <tr>
    <td align="center" width="50%">
      <picture>
        <source media="(prefers-color-scheme: dark)" srcset="../assets/screenshots/fr/explorer-dark.webp">
        <img src="../assets/screenshots/fr/explorer.webp" alt="Explorateur dédié">
      </picture>
      <br><strong>Explorateur dédié</strong>
    </td>
    <td align="center" width="50%">
      <picture>
        <source media="(prefers-color-scheme: dark)" srcset="../assets/screenshots/fr/vaults-dark.webp">
        <img src="../assets/screenshots/fr/vaults.webp" alt="Liste des coffres et déverrouillage automatique">
      </picture>
      <br><strong>Liste des coffres et déverrouillage automatique</strong>
    </td>
  </tr>
  <tr>
    <td align="center" width="50%">
      <picture>
        <source media="(prefers-color-scheme: dark)" srcset="../assets/screenshots/fr/transfer-dark.webp">
        <img src="../assets/screenshots/fr/transfer.webp" alt="Graphique de débit et progression des transferts">
      </picture>
      <br><strong>Graphique de débit et progression des transferts</strong>
    </td>
    <td align="center" width="50%">
      <picture>
        <source media="(prefers-color-scheme: dark)" srcset="../assets/screenshots/fr/activity-dark.webp">
        <img src="../assets/screenshots/fr/activity.webp" alt="Activité récente et espace dans la zone de notification">
      </picture>
      <br><strong>Activité récente et espace dans la zone de notification</strong>
    </td>
  </tr>
  <tr>
    <td align="center" width="50%">
      <picture>
        <source media="(prefers-color-scheme: dark)" srcset="../assets/screenshots/fr/vault-dark.webp">
        <img src="../assets/screenshots/fr/vault.webp" alt="Paramètres du coffre et gestion de la clé de récupération">
      </picture>
      <br><strong>Paramètres du coffre et gestion de la clé de récupération</strong>
    </td>
    <td align="center" width="50%">
      <picture>
        <source media="(prefers-color-scheme: dark)" srcset="../assets/screenshots/fr/general-dark.webp">
        <img src="../assets/screenshots/fr/general.webp" alt="Thème visuel et affichage en 12 langues">
      </picture>
      <br><strong>Thème visuel et affichage en 12 langues</strong>
    </td>
  </tr>
</table>

### Fenêtre Paramètres (navigation à gauche)

- **Coffres**
  Les cartes de coffres enregistrés sont regroupées par compte Google dans des sections repliables par ordre d’ajout. Lorsque plusieurs comptes Google sont connectés en même temps, vous pouvez déverrouiller et utiliser leurs coffres en parallèle sans changer de compte. En haut figurent **« Verrouiller tous les coffres »**, **« Importer un coffre existant »** et **« Créer un nouveau coffre »**. Chaque carte rassemble l’état, le dossier local, les boutons d’action (**« Déverrouiller »** / **« Verrouiller »**, **« Ouvrir dans CryptDrive »**, **« Ouvrir dans l’Explorateur »**, **« Paramètres »**) et le commutateur **« Déverrouiller automatiquement sur ce PC »**.
- **Compte**
  Prend en charge la connexion simultanée à plusieurs comptes Google, affichant adresse e-mail, espace libre et nombre de coffres. Ajoutez un compte via **« + Ajouter un compte Google… »** (avec guide modal OAuth en 12 langues et 3 étapes), utilisez le menu **« ⋯ »** en haut à droite de chaque carte pour **« Se déconnecter… »** (verrouille d’abord uniquement les coffres déverrouillés de ce compte) ou **« Retirer le compte… »** (supprime coffres enregistrés, clés de déverrouillage automatique, index de recherche et dossiers locaux de ce compte tout en conservant intactes les données chiffrées sur Google Drive), reconnectez un compte ou remplacez la clé JSON Google API partagée.
- **Général**
  Propose **« Apparence (thème) »** (Clair / Sombre / Automatique, bascule immédiate), la langue d’affichage (12 langues : 日本語, English, 简体中文, 繁體中文, 한국어, Español, Português (Brasil), Français, Deutsch, Bahasa Indonesia, ไทย, Tiếng Việt), le démarrage automatique à l’ouverture de session Windows, l’action au clic sur l’icône de la zone de notification, l’option de confirmation de suppression dans l’Explorateur CryptDrive et un raccourci vers le Gestionnaire d’informations d’identification Windows.
- **Mises à jour**
  Consultez la version et l’état des mises à jour (la version Microsoft Store se met à jour automatiquement).
- **À propos**
  Version, informations de compatibilité, guide de configuration, licence CryptDrive et mentions tierces directement dans l’application.

### Icône de la zone de notification et panneau « Activité récente »

- **Comportement par défaut** : Un clic gauche ou droit ouvre le panneau vertical style OneDrive de Windows 11 dans la zone de notification ; un double-clic gauche ouvre l’Explorateur CryptDrive (personnalisable dans **« Général »**).
- **Activité récente** : Affiche les transferts en cours et l’historique récent (envois, téléchargements, enregistrements sur le PC, déplacements, copies, renommages, suppressions, erreurs) du plus récent au plus ancien. L’historique reste uniquement en mémoire et est effacé au verrouillage du coffre. L’espace disponible de chaque compte Google connecté apparaît en bas.

---

## Utilisation quotidienne

### Explorateur CryptDrive

Gérez vos coffres avec le ressenti natif de l’Explorateur Windows 11 (onglets, barre d’adresse, Volet de navigation, 7 modes d’affichage, `F2` renommer, `Delete` supprimer, sélection par cadre [additive avec les cases à cocher activées], `Ctrl+N` nouvelle fenêtre, `Ctrl+F` recherche, `Ctrl+L` pour afficher le chemin local réel et contraste Clair/Sombre Windows 11 Fluent 2).

- **Envois** : Glisser-déposer, **« Ajouter des fichiers… »**, **« Ajouter un dossier… »** ou `Ctrl+V` depuis l’Explorateur Windows. Les fichiers sont chiffrés et transmis directement sans copie temporaire sur le stockage local. Une fenêtre de transfert avec graphique de débit et barre fluide à 60 ips permet de mettre en pause, reprendre ou annuler, et les transferts continuent même si vous fermez l’explorateur. Pendant les transferts, les API natives Windows empêchent la mise en veille automatique, vérifient l’espace libre local et Google Drive et avertissent avant un arrêt/redémarrage.
- **Déplacement et copie dans un coffre** : Glisser, `Ctrl+X` → `Ctrl+V` ou `Ctrl+C` → `Ctrl+V`. Exécuté intégralement dans le cloud sans téléchargement ni renvoi. Vous pouvez aussi coller les éléments copiés dans l’Explorateur Windows.
- **Ouvrir des fichiers** : Ouvrez vidéos, audios et documents dans vos applis par défaut (les fichiers uniquement en ligne se téléchargent avec barre de progression et les modifications se synchronisent vers le coffre).
- **Enregistrer sur le PC…** : Déchiffre et exporte les fichiers ou dossiers sélectionnés vers le dossier local de votre choix (vérifie d’abord l’espace disponible et évite l’écrasement via `Nom (2)`).
- **Suppression et synchronisation multi-appareils** : La suppression s’exécute de façon non optimiste après confirmation, en déplaçant les fichiers (et le contenu des dossiers fichier par fichier) vers la Corbeille Google Drive (récupérables sous 30 jours, affichés sous leur nom chiffré `.c9r`). Les changements d’autres appareils sont vérifiés chaque minute et les éditions simultanées conservent les deux versions sans écrasement. Les fichiers temporaires (`desktop.ini`, `Thumbs.db`, `.DS_Store`, verrous Office `~$*`, `*.tmp`, `*.crdownload`, `*.part`) sont automatiquement exclus.

### Explorateur de fichiers natif Windows (Usage recommandé : Mode Standard vs Lecteur USB virtuel)

Les coffres déverrouillés s’utilisent directement depuis l’Explorateur de fichiers Windows et disparaissent dès le verrouillage. Le mode de montage étant **réglable par coffre**, voici la répartition recommandée selon vos fichiers :

- **Mode Standard (Intégration Explorateur · par défaut) = « Usage quotidien et fichiers modifiables »** : Idéal pour vos documents courants (Word / Excel / PowerPoint), notes, annotations PDF, projets en cours, documents consultés hors ligne en déplacement et PC sur lesquels vous ne souhaitez pas installer de pilote supplémentaire (Dokan). Seuls les fichiers ouverts sont mis en cache sur le PC, offrant une réouverture et une sauvegarde aussi rapides qu’un SSD local et des réécritures sans limite au-delà de 16 MiB (clic droit **« Toujours conserver sur cet appareil »** ou **« Libérer de l’espace »** à tout moment).
- **Mode Lecteur USB virtuel (`D:`–`Z:`, avec Dokan installé à part) = « Vidéos, livres numériques numérisés et coffres de sauvegarde »** : Idéal pour les vidéothèques (films et enregistrements avec avance rapide fluide), livres numériques et BD/mangas numérisés ou scannés (ouverture directe de gros PDF / ZIP / CBZ dans votre lecteur), archives d’images d’IA générative ou photos, et sauvegardes rarement modifiées. Seuls les blocs de 32 Kio utiles sont déchiffrés à la volée en RAM : même en ouvrant des dizaines de Go, la consommation SSD locale des fichiers reste à **0 octet**, sans besoin de « Libérer de l’espace » ni de cache déchiffré résiduel après verrouillage.
- **Double coffre recommandé et astuce d’envoi en masse** : Déverrouillez simultanément deux coffres distincts — par exemple **« Quotidien & Documents » en Mode Standard** et **« Vidéos, Livres numérisés & Sauvegardes » en Mode USB virtuel (`Z:`)** — pour cumuler leurs avantages (un déplacement entre deux coffres différents impose un déchiffrement puis un rechiffrement car chaque coffre possède sa propre clé maîtresse : regroupez donc les fichiers d’un même usage dans des dossiers au sein d’un seul coffre). En outre, **pour téléverser en bloc des centaines de fichiers, glissez-déposez (ou collez) directement dans « Explorateur CryptDrive » ci-dessus plutôt que via `Z:` ou le dossier intégré** : les dossiers de destination existants sont vérifiés en parallèle (jusqu’à 6 à la fois) sans double écriture sur le SSD, et vous évitez les lectures d’icônes de l’Explorateur Windows ainsi que les analyses en arrière-plan de Windows Defender pendant l’envoi, pour un transfert maximalement rapide et stable.

---

## Déverrouillage et sécurité

- **Gestion et robustesse du mot de passe** : Votre mot de passe n’est jamais enregistré et ne quitte jamais votre PC. Une copie locale du fichier de clé (`masterkey.cryptomator`) est protégée par Windows DPAPI pour une vérification rapide. Un nouveau coffre exige au moins 8 caractères, et nous recommandons vivement une **phrase secrète longue composée de plusieurs mots ou une chaîne aléatoire issue d’un gestionnaire de mots de passe** pour résister aux attaques par force brute hors ligne.
- **Déverrouiller automatiquement sur ce PC (activé par défaut lors de la création/du déverrouillage/de l’importation)** : Enregistre la clé de déverrouillage (pas votre mot de passe) dans le Gestionnaire d’informations d’identification Windows (protégé par DPAPI) sous `CryptDrive: <Nom>` (comme la case **« Déverrouiller automatiquement sur ce PC la prochaine fois »** est cochée par défaut dans les boîtes de création, déverrouillage et importation, décochez-la ou désactivez l’interrupteur sur la carte du coffre sur les PC portables ou partagés ; la réactivation depuis la carte du coffre demande toujours de confirmer le mot de passe).
- **Verrouiller** : Verrouille immédiatement en 1 clic dès qu’aucun transfert n’est en cours et qu’aucune autre application n’utilise de fichier (y compris un handle de lecture tel qu’une lecture vidéo). Met à zéro les octets de la clé en mémoire et masque l’entrée du Volet de navigation ainsi que les fichiers uniquement en ligne (en ne supprimant le dossier local que s’il ne contient plus de fichiers locaux). Les clés de déverrouillage automatique restent dans le Gestionnaire d’informations d’identification lors du verrouillage (pour les supprimer, désactivez **« Déverrouiller automatiquement sur ce PC »** sur la carte ou retirez le coffre/compte). Les fichiers ouverts ou épinglés restent déchiffrés dans `%USERPROFILE%\CryptDrive` après verrouillage : libérez-les par clic droit **« Libérer de l’espace »** ou verrouillez Windows avec `Win+L` avant de vous absenter.
- **Modèle de menaces, limites et socle de sécurité vérifiable en 4 couches (détails dans [SECURITY.md](../../SECURITY.md))** : Comme `masterkey.cryptomator` est stocké sur Google Drive, la confidentialité dépend de la robustesse du mot de passe (le chiffrement par clé matérielle ou passkey n’est pas pris en charge). Dates de modification, tailles, compteurs et nom du dossier du coffre ne sont pas chiffrés, et un attaquant disposant d’un accès en écriture à Google Drive peut supprimer, restaurer ou échanger des textes chiffrés sans détection. La portée OAuth correspond à l’accès complet Drive (`drive`). Bien qu’aucun audit manuel payant du code ou de la cryptographie par un tiers n’ait été réalisé, la transparence et la sécurité reposent sur 4 couches vérifiables : ① **Validation officielle Microsoft Store et distribution exclusive en MSIX signé par Microsoft** (aucun `.exe` autonome hors Store), ② **Code source intégralement public sur GitHub et signalement privé des vulnérabilités via [SECURITY.md](../../SECURITY.md)**, ③ **GitHub Secret Scanning (Push Protection) et surveillance continue des vulnérabilités Dependabot**, et ④ **Zéro serveur développeur** (communication HTTPS directe PC ⇄ API officielle Google et vérification automatisée par vecteurs de test RFC 3394 / RFC 5297 AES-SIV + Cryptomator VF8).
- **Clé de récupération (`XXXX-XXXX-…`)** : Permet de déverrouiller et réinitialiser le mot de passe en cas d’oubli. Consultable à tout moment dans **« Paramètres »** → **« Afficher la clé de récupération… »** (confirmation du mot de passe requise) ; sa copie évite l’historique et la synchronisation cloud du presse-papiers Windows.
- **Changement de mot de passe et `.bkup`** : Seul le fichier de clé est réécrit, l’opération est donc instantanée. Conformément à Cryptomator, l’ancien fichier est conservé en sauvegarde (`masterkey.cryptomator.XXXXXXXX.bkup`). En cas de suspicion de fuite de mot de passe, créez un nouveau coffre et transférez vos données plutôt que de simplement changer le mot de passe.
- **Retrait ou suppression de coffre (confirmation en 2 étapes)** : **« Retirer de la liste… »** supprime l’entrée, la clé de déverrouillage automatique, l’intégration Explorateur et le dossier local sur ce PC (fichiers hors ligne inclus), sans toucher au coffre sur Google Drive. **« Supprimer le coffre… »** (bouton rouge) exige la confirmation du mot de passe et la saisie manuelle de `delete my data` pour déplacer le coffre vers la Corbeille Google Drive et nettoyer le PC.

---

## Migration et cohabitation avec Cryptomator

CryptDrive lit et écrit le format Vault Format 8 (`SIV_GCM`) directement sans conversion : **il ne s’agit pas d’une migration à sens unique**. Vous pouvez utiliser le même coffre avec CryptDrive sous Windows et Cryptomator sur macOS, Linux et smartphone.

| Élément | Spécification compatible Cryptomator |
| --- | --- |
| Noms de fichiers | Chiffrement AES-SIV (`.c9r`) ; noms > 220 caractères scindés dans des dossiers `.c9s` |
| Contenu des fichiers | AES-256-GCM (blocs de 32 Kio) |
| Structure de dossiers | `dir.c9r` et sauvegarde `dirid.c9r` |
| Fichier de clé maître | `masterkey.cryptomator` (scrypt + RFC 3394 AES Key Wrap) ; changement de mot de passe mutuellement compatible |
| Sauvegardes de clé | `masterkey.cryptomator.XXXXXXXX.bkup` (4 premiers octets SHA-256) ; sauvegardes existantes conservées |
| Clé de récupération | **Format d’affichage différent** (44 mots anglais dans Cryptomator ; alphanumérique `XXXX-XXXX-…` dans CryptDrive). La clé sous-jacente étant identique, les clés de 44 mots restent valides dans Cryptomator |

Les primitives cryptographiques (scrypt, AES-SIV, RFC 3394, etc.) sont vérifiées par tests automatisés avec les vecteurs de test RFC publics. Voir [docs/architecture.md](../architecture.md).

---

## Limites de Google Drive

Spécifications en novembre 2026. Consultez les [limites d’utilisation de l’API Google Drive](https://developers.google.com/workspace/drive/api/guides/limits) pour les valeurs actuelles.

| Limite | Valeur | Impact dans CryptDrive |
| --- | --- | --- |
| Quota d’envoi | Jusqu’à 750 Go par jour et par compte | Les grandes migrations s’étalent sur plusieurs jours (reprise possible après ~24 heures) |
| Capacité | Espace du compte Google (partagé avec Gmail et Photos) | L’espace libre s’affiche dans **« Compte »** et la zone de notification |
| Taille maximale de fichier | Jusqu’à 5 To par fichier | Aucune limite pratique |
| Limite d’utilisateurs (appli non validée) | 100 utilisateurs au total | Large pour un usage personnel, familial ou en petit groupe |
| Expiration de session | 7 jours si le statut est « En test » | Passez en **« En production »** selon le guide pour éviter les reconnexions |
| Coût de l’API | Gratuit en usage normal | Aucune facturation sans compte de facturation lié |

---

## Confidentialité, désinstallation et dépannage

### Confidentialité

Dans l’intégration Google Drive actuelle, CryptDrive n’exploite aucun serveur développeur ; les données du coffre transitent directement en HTTPS entre votre PC et l’API Google Drive (séparément, des requêtes en lecture seule `GET`/`HEAD` sans données utilisateur sont envoyées à GitHub Pages pour la page de fin de connexion, la vérification d’accès au guide, le texte `ai-prompts.json` et les fichiers du coffre démo avant achat. Sur le Microsoft Store, l’achat et la vérification de licence utilisent uniquement le Microsoft Store et l’API native `Windows.Services.Store`, sans serveur développeur). Les jetons OAuth et copies de clés sont protégés par Windows DPAPI, les index locaux par AES-256-GCM, et aucune télémétrie ni statistique n’est transmise. *(Remarque : Si de futures mises à jour ajoutent d’autres intégrations telles que OneDrive, les mécanismes d’authentification ou de communication peuvent évoluer et seront indiqués dans les notes de version et la Politique de confidentialité.)* Voir la [Politique de confidentialité](https://hinatamaxxx.github.io/CryptDrive/privacy.html?lang=fr) ([docs/privacy.html](../privacy.html)).

### Désinstallation

Désinstallez depuis **Paramètres → Applications → Applications installées** de Windows. Vos coffres chiffrés sur Google Drive restent intacts.

Avec la version Microsoft Store, les **clés de déverrouillage automatique dans le Gestionnaire d’informations d’identification** et les **fichiers déchiffrés dans `%USERPROFILE%\CryptDrive`** restent après désinstallation. Si vous n’en avez plus besoin, désactivez **« Déverrouiller automatiquement sur ce PC »** sur chaque carte avant de désinstaller (ou utilisez **« ⋯ » → « Retirer le compte… »** dans **« Compte »** pour supprimer ensemble clés et dossiers locaux du compte), ou supprimez manuellement les entrées `CryptDrive:` du Gestionnaire d’informations d’identification Windows et `%USERPROFILE%\CryptDrive`.

### Dépannage

| Symptôme | Cause fréquente et solution |
| --- | --- |
| `redirect_uri_mismatch` | Le type de client OAuth n’est pas **« Application de bureau »** |
| `access_denied` / appli bloquée | Le statut est resté « En test » — cliquez sur **« Publier l’application »** dans Audience |
| Déconnexion après ~7 jours | Le statut de publication est resté « En test » |
| Accès à Google Drive non accordé | La case d’autorisation Google Drive a été décochée sur l’écran de consentement |
| Limite d’envoi quotidienne atteinte | Plafond de 750 Go/jour de Google Drive — réessayez après ~24 heures |
| Message « Dossier/Fichier en cours d’utilisation » lors d’un écrasement sur Lecteur USB virtuel | Écraser dans un dossier ouvert dans l’Explorateur de fichiers (notamment avec de gros installateurs `.exe` / `.msi`) peut chevaucher l’analyse de Windows Defender ou la lecture d’icônes. Patientez quelques secondes (jusqu’à quelques dizaines de secondes pour les gros fichiers) puis cliquez sur **Réessayer**, ou fermez le dossier de destination avant de copier |

Dans la version Microsoft Store, les journaux quotidiens sont enregistrés dans `%LOCALAPPDATA%\Packages\hinatamaxxx.CryptDrive_5ge8cg72y6bre\LocalCache\Local\CryptDrive\logs`.

---

## Historique des versions

*Publié après la phase de prototypes et refonte complète v0.7–v0.18 (2026/10–11), supprimant toute dépendance à des outils externes au profit d’un moteur de chiffrement C# pur et d’une intégration native Windows 11.*

- **v1.1.7** (2026/12/21) : Unification et allègement de la gestion interne d’état entre le mode Standard et le mode lecteur USB virtuel, améliorant la précision de détection des changements lors des synchronisations parallèles ; renforcement de la protection d’exclusion des liens symboliques et jonctions externes en mode Standard, suppression prioritaire des fichiers temporaires de consultation et réactivité à la fermeture de l’application et à l’arrêt de Windows, ainsi que l’effacement mémoire des clés à l’arrêt du pont.
- **v1.1.6** (2026/12/20) : Renforcement de l’effacement mémoire (mise à zéro) lors de l’écriture en streaming de fichiers volumineux sur un lecteur USB virtuel et du traitement des noms de fichiers chiffrés ; amélioration de la reprise après échec partiel lors du déploiement de dossiers en mode Standard, de la vérification cryptographique des en-têtes lors de la synchronisation de fichiers vides et des protections à la suppression des noms longs (.c9s) et des dossiers aux noms particuliers.
- **v1.1.5** (2026/12/20) : Nouvelle tentative automatique et sauvegarde sous un autre nom en cas de coupure temporaire ou de conflit lors de l’enregistrement sur un lecteur USB virtuel, montage en lecture seule pour les dossiers partagés sans droit d’écriture et protection des fichiers déplacés pendant la suppression d’un dossier ; lecture anticipée plus stable pour la vidéo, synchronisation des changements plus réactive avec de nombreux dossiers et meilleure régulation des nouvelles tentatives en cas d’erreur.
- **v1.1.4** (2026/12/19) : Recherche de mises à jour Microsoft Store intégrée et « Mettre à jour et redémarrer » sécurisé (protège transferts actifs et fichiers ouverts, détecte les mises à jour externes du Store et redémarre proprement) ; politique de confidentialité enrichie sur la désinstallation.
- **v1.1.3** (2026/12/19) : Compatibilité renforcée avec les noms NFD Cryptomator sur macOS / iOS, dates antérieures à 1601 et récupération automatique des fichiers d’état locaux corrompus.
- **v1.1.2** (2026/12/19) : Raccourcis du menu Démarrer harmonisés 1:1 : « CryptDrive » ouvre Paramètres et « CryptDrive Explorer » ouvre l’explorateur intégré.
- **v1.1.1** (2026/12/19) : Restauration en ligne améliorée des licences Microsoft Store juste après installation sur un autre PC ou via « Restaurer l’achat ».
- **v1.1.0** (2026/12/18) : Mode Lecteur USB virtuel (Dokan, D:–Z:) avec 0 octet de SSD local ; bouton effacer la recherche (×), détection automatique des coffres supprimés/en corbeille, retour au premier plan après connexion et mise en page Paramètres 16:9.
- **v1.0.3** (2026/12/14) : Lancement initial sur le Microsoft Store (12 langues, coffre démo en lecture seule sans configuration, garde-fou OAuth avant achat et prompt gratuit par IA).

---

## Développeurs et licence

### Compiler depuis les sources (.NET 10 SDK requis)

```powershell
dotnet build CryptDrive.slnx -c Release
dotnet test CryptDrive.slnx -c Release
.\Pack-StoreMsix.ps1      # Paquet MSIX et visuels Microsoft Store
```

Pour confier l’installation à un agent IA, consultez [AGENTS.md](../../AGENTS.md).

### Licence

Le code source est public. Chacun peut le consulter et l’auditer, et **vous êtes libre de compiler CryptDrive depuis le code source pour votre propre usage, personnel ou professionnel** ([LICENSE.txt](../../LICENSE.txt)). La version Microsoft Store est également autorisée pour un usage personnel et en entreprise.

Toutefois, il est interdit de distribuer, publier, partager ou vendre à des tiers des exécutables compilés, installateurs, paquets ou versions modifiées. Les compilations personnelles ne disposent pas de mises à jour automatiques ; pour une installation prête à l’emploi avec mises à jour automatiques, procurez-vous CryptDrive sur le Microsoft Store.

CryptDrive est fourni **« EN L’ÉTAT » (AS IS)** sans garantie d’aucune sorte ; toutefois, cette limitation ne s’applique pas aux dommages causés par une faute intentionnelle ou une négligence grave du titulaire des droits d’auteur, ni dans les cas où l’exonération ou la limitation de responsabilité n’est pas autorisée par la loi japonaise sur les contrats de consommation ou toute autre loi impérative de protection des consommateurs applicable. Lorsque le titulaire des droits d’auteur est responsable d’une négligence légère en vertu de la loi japonaise sur les contrats de consommation ou d’autres lois applicables, sa responsabilité est plafonnée au montant effectivement payé par l’utilisateur pour la licence du logiciel. Il vous incombe de conserver des sauvegardes indépendantes de vos fichiers importants sur un autre support (voir [LICENSE.txt](../../LICENSE.txt) et la [Politique de confidentialité](https://hinatamaxxx.github.io/CryptDrive/privacy.html?lang=fr)).

Les composants tiers utilisés en interne (.NET Runtime / WPF, Vanara, GitHub Octicons, DokanNet, LTRData.Extensions) sont soumis à leurs licences MIT respectives ([THIRD-PARTY-NOTICES.txt](../../THIRD-PARTY-NOTICES.txt) ; les binaires natifs d’exécution Windows du paquet autonome sous les licences de redistribution Microsoft .NET Library / Windows SDK ; la bibliothèque optionnelle `Dokan` Library v2 [`dokan2.dll` / `dokan2.sys`] pour le mode lecteur USB virtuel n’est pas incluse et doit être installée séparément par l’utilisateur s’il souhaite l’utiliser). Le moteur de chiffrement, le client Google Drive API v3 et l’Explorateur CryptDrive (`src/CryptDrive/Explorer`) sont implémentés en C# à partir de spécifications publiques, du thème WPF Fluent .NET 10 (MIT) et des API publiques Windows (voir [docs/architecture.md](../architecture.md)).
