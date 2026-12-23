export default {
  groups: [
    { title: "Premiers pas", ids: ["start", "import", "update"] },
    { title: "Recherche et lecture", ids: ["search", "chats", "dates", "zoom", "missing"] },
    { title: "Organisation des contenus", ids: ["projects", "library", "memory", "archive"] },
    { title: "Fiabilité et transfert", ids: ["journal", "conflicts", "backup", "storage", "diagnostics"] },
    { title: "Paramètres et accès", ids: ["settings", "access", "llm"] }
  ],
  topics: {
    start: {
      title: "Installation et premier lancement",
      summary: "Les archives fonctionnent sur cet ordinateur et gardent les conversations, les pièces jointes et les paramètres dans un dossier local. Le travail courant ne nécessite ni modèle ni connexion réseau.",
      steps: [
        "Lancez l’installateur Alexish Archive avec votre propre compte Windows, choisissez la langue et le dossier du programme. Les droits d’administrateur ne sont pas nécessaires pour une installation dans votre profil.",
        "Suivez l’assistant de configuration : choisissez un thème et un dossier de données distinct, puis activez si vous le souhaitez l’import automatique, les sauvegardes et les modèles. Les étapes facultatives se sautent avec « Configurer plus tard ».",
        "Après le choix du navigateur, la section « Recherche » s’ouvre. Vous pouvez relancer l’assistant depuis « Paramètres » → « Général » avec « Lancer l’assistant de configuration ».",
        "Fermer l’onglet n’arrête pas les archives : elles continuent de travailler dans la zone de notification. Pour quitter complètement, utilisez l’icône de la zone de notification ; le service et PostgreSQL s’arrêtent alors.",
        "Le bouton ⓘ à côté du titre d’une section ou la touche F1 ouvre les instructions de la section active. Le bouton « Revenir à » ramène au même endroit en conservant les filtres, la sélection et le défilement."
      ],
      note: "L’installation exige un disque Windows local avec des autorisations de fichiers. Les dossiers réseau et les liens symboliques ne sont pas pris en charge.",
      keywords: ["installation", "premier lancement", "assistant", "zone de notification", "F1", "aide", "installer"]
    },
    import: {
      title: "Importer des exports",
      summary: "Les archives acceptent les exports officiels de ChatGPT, Claude, DeepSeek, Gemini et Grok, ainsi que leur propre format Archive. L’import s’effectue localement.",
      steps: [
        "Ouvrez « Paramètres » → « Import et collecte » et cliquez sur « Importer un export ». Choisissez la source et le fichier : ChatGPT et Claude acceptent ZIP ou JSON, DeepSeek demande un ZIP de version 3, Gemini demande un Google Takeout avec l’historique d’activité HTML en russe et Grok un ZIP xAI.",
        "Indiquez un nom de compte permanent. Utilisez des noms différents pour des comptes différents et conservez l’ancien nom lors d’un nouvel import du même compte.",
        "Pour surveiller des dossiers automatiquement, cliquez sur « Import automatique » dans la même section, ajoutez des dossiers locaux, indiquez si besoin le compte du dossier, choisissez le traitement du fichier source puis cliquez sur « Enregistrer les paramètres ».",
        "Activez « Activer l’import automatique » et, au besoin, les notifications, puis cliquez sur « Vérifier les téléchargements ». « Arrêter la vérification » interrompt le parcours en cours et « Mettre l’import automatique en pause » arrête les nouvelles tâches automatiques.",
        "Suivez l’avancement dans « File et historique », les originaux dans « Originaux » et les mises à jour litigieuses dans « Conflits »."
      ],
      note: "Le dossier « Téléchargements » est en lecture seule pour les archives : impossible d’en déplacer un fichier ou d’y enregistrer quoi que ce soit. Dans les ZIP mixtes Gemini et xAI, seule la partie autorisée est conservée.",
      keywords: ["import", "export", "import automatique", "téléchargements", "chatgpt", "claude", "deepseek", "gemini", "grok", "archive"]
    },
    search: {
      title: "Discussions et recherche",
      summary: "La recherche globale trouve les discussions, messages, pièces jointes, mémoires, projets, bibliothèques et événements techniques parmi les éléments accessibles.",
      steps: [
        "Dans « Recherche », saisissez des mots ou une expression. Le mode « Mots et expressions » utilise l’index plein texte de PostgreSQL ; « Texte exact / code » cherche une occurrence littérale, signes et fragments de code compris.",
        "Dépliez « Filtres » à gauche et limitez au besoin le type, le format, le nom, la taille, les dates, le modèle, la source, le projet ou l’affichage des archives. Les conditions s’appliquent immédiatement.",
        "Cliquez sur « Rechercher » ou appuyez sur Entrée. Le nombre de résultats et l’avancement s’affichent au-dessus de la liste ; « Annuler la recherche » interrompt une requête longue.",
        "Sélectionnez une ligne pour ouvrir l’élément dans « Aperçu ». Pour un extrait trouvé, utilisez la surbrillance et le bouton « Ouvrir la discussion » ou « Ouvrir dans l’aperçu ».",
        "Enregistrez une combinaison utile de conditions avec « Enregistrer le jeu » ; jusqu’à 20 jeux sont disponibles dans la liste « Jeu de recherche ». « Réinitialiser les filtres » efface les conditions."
      ],
      note: "La section « Discussions » propose des filtres par source, modèle et catégorie. « Recherche » possède aussi un mode « Avec LLM » : il n’envoie la question et les extraits qu’au modèle choisi et seulement après confirmation.",
      keywords: ["recherche", "discussions", "filtres", "trouver", "fts", "exact", "jeu", "recherche avec llm"]
    },
    chats: {
      title: "Discussions et lecture",
      summary: "La section « Discussions » liste les conversations ; l’aperçu de droite montre les messages, les pièces jointes, les branches et l’historique des modifications.",
      steps: [
        "Ouvrez « Discussions », choisissez une conversation dans la liste ou triez la liste par titre. Vous pouvez la filtrer par source, modèle et catégorie.",
        "Dans l’aperçu, faites défiler la conversation : le fil charge les messages au fur et à mesure. Les boutons de l’en-tête vont au début ou à la fin et modifient les options d’affichage.",
        "Ouvrez les réglages d’affichage des messages avec le bouton en forme d’engrenage : la date et l’heure sont actives par défaut et les champs techniques s’affichent séparément.",
        "Utilisez « Rechercher dans la discussion » pour chercher à l’intérieur d’une conversation. Les signets permettent de revenir à un message et le panneau des branches montre les réponses alternatives si la source les a conservées.",
        "« Modifier » crée une version de travail : l’original et l’historique restent disponibles. La position de lecture est mémorisée séparément pour chaque discussion."
      ],
      note: "Vous pouvez attribuer une catégorie manuellement via « Actions » ; le choix manuel prime sur la suggestion d’un modèle.",
      keywords: ["discussions", "conversation", "lecture", "aperçu", "signets", "branches", "modification", "catégorie"]
    },
    dates: {
      title: "Dates de la liste des discussions (0.8.2)",
      summary: "Depuis la version 0.8.2, la colonne de date de « Discussions » affiche la signification de date choisie et non plus toujours la date de modification dans les archives.",
      steps: [
        "Ouvrez « Discussions » et cliquez sur « Colonnes et formats » au-dessus de la liste. Dans « Date dans la liste des discussions », choisissez « Dernier message », « Création de la conversation », « Ajouté aux archives » ou « Modifié dans les archives ».",
        "« Dernier message » est le nouveau mode par défaut : c’est la date la plus récente d’un message utilisateur ou assistant selon l’horodatage de la source. Les heures d’import et de modification ne comptent pas.",
        "« Création de la conversation » prend la date de création de la source. En son absence, la date du premier message connu s’affiche avec « ≈ » et une explication dans l’infobulle.",
        "« Ajouté aux archives » et « Modifié dans les archives » sont des modes explicites distincts. Ils ne remplacent pas la date de la conversation et ne s’appliquent pas automatiquement à la place du dernier message.",
        "La date et l’heure de chaque message s’activent séparément dans les paramètres d’affichage de la discussion. Les dates techniques comme l’heure d’import restent masquées dans l’aperçu normal."
      ],
      note: "Après la mise à jour, l’ancienne combinaison « Modifié dans les archives » pour le tri par date passe une fois à « Dernier message ». Un mode choisi explicitement est conservé après redémarrage.",
      keywords: ["dates", "0.8.2", "dernier message", "création de la conversation", "ajouté", "modifié", "≈", "discussions"]
    },
    zoom: {
      title: "Zoom du texte",
      summary: "Le zoom modifie uniquement la taille du texte dans la zone de lecture et n’agrandit ni les listes, ni les panneaux, ni l’en-tête des archives.",
      steps: [
        "Ouvrez une conversation ou un document texte. Dans l’en-tête de l’aperçu, repérez le groupe compact « − 100% + ».",
        "Les boutons « − » et « + » modifient le zoom de 10 points de pourcentage, entre 70% et 200%. Cliquez sur le nombre pour revenir immédiatement à 100%.",
        "Le zoom des discussions et celui des documents sont enregistrés séparément : changer le zoom d’un document ne décale pas celui d’une conversation. Les valeurs sont conservées d’un élément à l’autre et après redémarrage.",
        "Lors d’un changement de zoom de la discussion, le premier message lisible reste à sa place. Les images et les PDF utilisent leurs propres boutons d’aperçu."
      ],
      note: "Le zoom du texte ne remplace ni le zoom de page du navigateur ni la mise à l’échelle DPI de Windows.",
      keywords: ["zoom", "taille du texte", "police", "70", "200", "100%", "document", "discussion"]
    },
    projects: {
      title: "Projets",
      summary: "Un projet réunit des discussions, pièces jointes, enregistrements de mémoire et autres contenus liés dans un même espace de travail.",
      steps: [
        "Ouvrez « Projets » et cliquez sur « Nouveau projet ». Saisissez un nom et, si vous le souhaitez, une description, puis enregistrez.",
        "Choisissez un projet dans la liste de gauche. « Ajouter des objets » ouvre la sélection des contenus des archives ; cochez les lignes souhaitées et confirmez.",
        "Pour retirer un contenu, sélectionnez-le dans la liste du projet et cliquez sur « Exclure du projet ». L’objet reste dans les archives ; seul son lien avec ce projet disparaît.",
        "Le champ de recherche et les filtres « Sources » et « LLM » aident à trouver un projet. Le filtre « Sans projet » montre les contenus qui n’appartiennent à aucun projet.",
        "Les suggestions du modèle s’ouvrent avec « Suggestions ». Appliquer un lien ajoute l’objet au projet sans écraser le nom, la description ni les exclusions manuelles."
      ],
      note: "Archiver un projet le masque dans les listes de travail. L’accès d’un agent externe au projet s’active séparément dans « Paramètres » → « Connexions et accès ».",
      keywords: ["projets", "projet", "liens", "ajouter", "exclure", "suggestions"]
    },
    library: {
      title: "Bibliothèque",
      summary: "Une bibliothèque est une sélection thématique de contenus. Une bibliothèque ordinaire se remplit à la main ; une bibliothèque dynamique rassemble les objets selon des règles.",
      steps: [
        "Ouvrez « Bibliothèque » et cliquez sur « Nouvelle bibliothèque ». Choisissez le type « Ordinaire » ou « Dynamique », donnez un nom et enregistrez.",
        "Ajoutez des contenus à une bibliothèque ordinaire avec « Ajouter des contenus » ou via « Actions » → « Ajouter à la bibliothèque ». « Exclure de la bibliothèque » retire un élément.",
        "Pour une bibliothèque dynamique, définissez des règles : types, nom, extension, source, modèle, projet, taille et dates. Les objets correspondants apparaissent automatiquement.",
        "Un contenu exclu manuellement d’une bibliothèque dynamique ne revient qu’après avoir retiré l’exclusion avec « Remettre dans la sélection ».",
        "À gauche figurent les catégories par type et vos bibliothèques ; « Sans lien » montre les fichiers sans lien avec une discussion."
      ],
      note: "Supprimer une bibliothèque n’efface que la sélection et ses liens : les contenus restent dans les archives. L’accès d’un agent à une bibliothèque se règle dans « Connexions et accès ».",
      keywords: ["bibliothèque", "sélection", "dynamique", "ordinaire", "règles", "exclusions", "sans lien"]
    },
    memory: {
      title: "Mémoire",
      summary: "La section « Mémoire » conserve les enregistrements et instructions durables issus des profils importés.",
      steps: [
        "Ouvrez « Mémoire » et choisissez un enregistrement ou filtrez la liste par source, modèle et catégorie à gauche.",
        "Dans l’aperçu de l’enregistrement, attribuez une catégorie : « À propos de moi », « Préférences », « Instructions pour l’IA » ou « Savoirs et expérience ». Le choix manuel prime sur le choix automatique.",
        "« Modifier » crée une version de travail du texte. L’original, l’historique des modifications et les changements entrants restent disponibles dans l’aperçu.",
        "« Contradictions » lance une analyse par le modèle choisi : il cherche d’éventuelles divergences et des références aux sources d’origine. Le propriétaire modifie le texte d’un enregistrement litigieux.",
        "Les enregistrements et instructions peuvent être liés à un projet ou à une bibliothèque via « Actions » ; les liens ne modifient pas le texte d’origine."
      ],
      note: "Les enregistrements et instructions sont fermés aux modèles externes par défaut. L’interrupteur « Accès aux modèles » de l’aperçu ouvre l’accès et exige aussi les autorisations de la connexion.",
      keywords: ["mémoire", "enregistrements", "instructions", "catégorie", "contradictions", "original", "modifier"]
    },
    missing: {
      title: "Tirets et fichiers absents",
      summary: "Un tiret et un message d’original absent ne disent pas la même chose : le premier signale qu’une valeur de champ manque, le second que les octets du fichier n’étaient pas dans l’export.",
      steps: [
        "Un tiret « — » dans une colonne ou une propriété signifie que les archives n’ont pas reçu cette valeur de la source : par exemple, une conversation n’a pas de date de création, de modèle, de taille ou de projet enregistrés.",
        "Ce n’est ni un enregistrement vide ni une erreur d’affichage. Si la date de création est inconnue, « Discussions » affiche « ≈ » d’après le premier message connu ; une date exacte n’est jamais inventée.",
        "« Original non enregistré » près d’une pièce jointe ou « L’original est indisponible » à l’ouverture signifient que le lien existe, mais que les archives n’ont pas les octets du fichier.",
        "Vérifiez l’export : des pièces jointes peuvent manquer ou ne pas avoir été disponibles pour la source. Les archives ne téléchargent pas de fichiers chez le fournisseur et ne reconstituent pas d’octets manquants à partir du nom.",
        "Dans « Paramètres » → « Stockage », consultez « Liens sans fichier enregistré » et cliquez sur « Vérifier les fichiers des archives ». Un fichier enregistré endommagé ou absent est restauré à partir d’une sauvegarde vérifiée."
      ],
      note: "Si un fichier n’est pas pris en charge par l’aperçu intégré, téléchargez l’original et ouvrez-le dans une application adaptée.",
      keywords: ["tiret", "—", "absent", "lien", "sans fichier", "original non enregistré", "indisponible", "≈"]
    },
    archive: {
      title: "Archives et retrait des éléments actifs",
      summary: "La section « Archives » conserve les objets retirés des listes ordinaires. Vous pouvez les restaurer ou les retirer des éléments actifs tout en gardant l’original.",
      steps: [
        "Pour retirer un contenu des listes de travail, sélectionnez-le et choisissez « Déplacer vers les archives ». Confirmez : l’objet disparaît des sections ordinaires, mais son contenu et ses liens sont conservés.",
        "Dans « Archives », choisissez un objet et cliquez sur « Restaurer » ou « Remettre dans la liste ». Pour une discussion, l’accès aux modèles reste désactivé après restauration jusqu’à autorisation distincte.",
        "« Supprimer des éléments actifs » est disponible pour les discussions, la mémoire et les fichiers. L’enregistrement reste dans les archives avec une marque de suppression ; un nouvel import ne le remet pas dans les actifs.",
        "Pour un objet archivé, le propriétaire peut délivrer un laissez-passer unique : choisissez la connexion et la durée, cliquez sur « Délivrer le laissez-passer » et transmettez l’identifiant séparément de la clé. Le laissez-passer vaut pour une requête."
      ],
      note: "Les objets archivés sont masqués à la recherche ordinaire, aux pièces jointes et à la lecture par les agents. Archiver un projet ou une bibliothèque les masque aussi pour l’agent désigné.",
      keywords: ["archives", "archiver", "restaurer", "supprimer des actifs", "accès unique", "laissez-passer"]
    },
    journal: {
      title: "Journal et sa largeur",
      summary: "Le journal à droite de « Paramètres » montre les problèmes actifs et l’historique des événements, imports, conflits et actions du propriétaire.",
      steps: [
        "Ouvrez « Paramètres » : le journal se trouve à droite. En haut figurent les problèmes actifs avec leur cause et une action possible, en dessous l’historique des événements.",
        "Le filtre « Tout / Importants / Critiques » change les entrées affichées. « Actualiser », « Copier » et « Enregistrer dans un fichier » permettent de transmettre les informations sans les recopier.",
        "Faites glisser le bord gauche du journal à la souris, ou placez-y le focus et utilisez les touches ← et →. La largeur se règle entre 280 et 2000 pixels.",
        "Le bouton de repli réduit le journal à une bande étroite et rétablit la largeur choisie au dépliage. Dans une fenêtre étroite, la largeur affichée est temporairement limitée, mais la valeur enregistrée n’est pas perdue.",
        "Le bouton « Aller à la section » d’un événement ouvre la zone de paramètres ou de tâches correspondante. Le journal ne remplace pas une sauvegarde."
      ],
      note: "La largeur du journal est enregistrée dans les paramètres de l’interface et suit le dossier de travail. Les valeurs supérieures à l’ancienne limite de 640 pixels sont prises en charge.",
      keywords: ["journal", "largeur", "historique", "problèmes", "événements", "filtre", "640", "2000", "280"]
    },
    conflicts: {
      title: "Conflits d’import",
      summary: "Un conflit apparaît lorsqu’un même objet arrive dans une nouvelle version, mais que les archives ne peuvent pas choisir le texte automatiquement en toute sécurité.",
      steps: [
        "Ouvrez « Paramètres » → « Import et collecte » → « Exports d’origine » ou cliquez sur « Ouvrir les conflits » dans le journal ou le résultat d’un import.",
        "Trouvez l’enregistrement litigieux et cliquez sur « Comparer ». Les archives affichent la version actuelle, la version entrante de la source et, si disponible, l’original précédent.",
        "Si une discussion ou un enregistrement a été modifié à la main, lisez les différences et choisissez « Garder l’actuelle » ou « Accepter la nouvelle ». Vous pouvez modifier « Texte fusionné » puis cliquer sur « Enregistrer la fusion ».",
        "Si la source ne permet pas un rapprochement fiable, « Garder dans l’original » est disponible : l’enregistrement n’est pas inséré automatiquement et le fichier reste dans les originaux.",
        "Une décision ne peut pas être rouverte : les numéros de version périmés sont refusés. L’absence d’un enregistrement dans un nouveau paquet ne supprime rien."
      ],
      note: "Une nouvelle version n’est acceptée automatiquement que si sa date est fiablement plus récente et sans modifications manuelles. À date égale ou inconnue, les archives demandent une décision. Vous pouvez sélectionner plusieurs conflits et appliquer une décision à tous les enregistrements sélectionnés — les archives demandent une confirmation avant d’appliquer, et les brouillons de fusion obsolètes sont ignorés avec leur propre statut.",
      keywords: ["conflit", "comparer", "version", "accepter", "garder", "fusionner", "import"]
    },
    backup: {
      title: "Sauvegarde et restauration",
      summary: "Une sauvegarde contient un vidage de la base, les originaux selon le manifeste, des paramètres vérifiables et des sommes de contrôle. Elle est facultative, mais protège des pertes de disque et des erreurs.",
      steps: [
        "Ouvrez « Paramètres » → « Sauvegarde ». Activez « Créer automatiquement des sauvegardes », choisissez un dossier sur un autre support physique, puis définissez l’intervalle et la durée de conservation.",
        "Cliquez sur « Sauvegarder maintenant » ou « Enregistrer ». Un intervalle de 0 n’autorise que le mode manuel ; une conservation de 0 jour signifie sans limite. Les anciennes sauvegardes à composition inconnue ne sont pas supprimées.",
        "Pour SFTP, cliquez sur « Sauvegarde SFTP », conservez la clé de récupération séparément des sauvegardes et indiquez serveur, dossier, utilisateur, mot de passe et empreinte de la clé d’hôte au format SHA256:.",
        "Pour restaurer, cliquez sur « Restaurer une sauvegarde », choisissez une sauvegarde locale ou listée par SFTP et un nouveau dossier vide. Les archives vérifient le vidage et chaque original, puis ouvrent un stockage distinct.",
        "La restauration n’écrase pas les archives actuelles et désactive les anciennes connexions et clés de modèles. Après ouverture, vérifiez pièces jointes, autorisations et planifications."
      ],
      note: "Les clés API et les secrets DPAPI ne sont pas inclus dans une sauvegarde. La restauration sur un autre ordinateur demande la clé de récupération SFTP.",
      keywords: ["sauvegarde", "copie", "restaurer", "sftp", "planification", "conservation"]
    },
    storage: {
      title: "Déplacement du stockage",
      summary: "Le dossier de travail des archives peut être déplacé vers un autre disque local ou amovible. L’ancien dossier reste un point de retour.",
      steps: [
        "Ouvrez « Paramètres » → « Stockage » et cliquez sur « Changer d’emplacement ». Choisissez un dossier vide distinct sur un disque local ou amovible.",
        "Cliquez sur « Vérifier l’emplacement » : les archives estiment l’espace nécessaire avec une marge, puis « Déplacer les archives » devient disponible.",
        "Confirmez le déplacement. Les archives terminent les tâches actives, arrêtent PostgreSQL, copient le cluster, les fichiers et les paramètres locaux, vérifient les sommes de contrôle et testent la nouvelle base.",
        "Une fois la vérification réussie, le nouveau dossier s’ouvre. Si l’enregistrement n’a pas repris automatiquement, relancez les archives avec la même commande ou le même raccourci.",
        "Pour revenir à l’état du dossier précédent, ouvrez la même fenêtre et cliquez sur « Revenir au dossier précédent ». Les nouvelles données restent dans le dossier actuel et seront disponibles lors d’un nouveau basculement."
      ],
      note: "Si le disque de travail est indisponible, fermez l’application et lancez-la avec --storage-rollback ; pour un dossier non standard, ajoutez l’ancien argument --data. Les dossiers de sauvegarde et SFTP ne sont pas remplacés par le déplacement.",
      keywords: ["déplacement", "stockage", "basculement", "retour", "rollback", "disque", "dossier"]
    },
    settings: {
      title: "Paramètres",
      summary: "Les paramètres sont regroupés par catégories à gauche, le formulaire choisi s’ouvre au centre et le journal des événements se trouve à droite.",
      steps: [
        "« Général » : langue, onglet de démarrage, lancement automatique, ouverture des archives au démarrage, notifications de problèmes, navigateur des archives et « Lancer l’assistant de configuration ».",
        "« Apparence » : thème, police de l’interface, taille de police, densité des listes, taille du texte des discussions et documents, police du code. Les changements s’appliquent tout de suite.",
        "« Stockage » : dossier actuel, volume des données, espace libre, vérification des originaux, assistant d’organisation, réindexation de la recherche et déplacement.",
        "« Import et collecte » : dossier des journaux Codex et import. « Sauvegarde » : copies, planification et SFTP.",
        "« Modèles de langage » : connexions, autorisations de données et de tâches, limites et test de connexion. « Connexions et accès » : agents externes, extension et réseau local.",
        "« Catégories de discussions », « Tâches en cours » et « À propos » : renommage des catégories, file et planifications LLM, version, build, historique des changements et recherche de mises à jour dans un dossier."
      ],
      note: "Chaque formulaire n’enregistre que ses propres champs. Les modifications non enregistrées dans une autre catégorie restent dans ce formulaire jusqu’au changement ou à la fermeture de la page.",
      keywords: ["paramètres", "général", "apparence", "stockage", "sauvegarde", "modèles de langage", "catégories", "à propos"]
    },
    access: {
      title: "Accès et confidentialité",
      summary: "Par défaut, les archives n’écoutent que sur 127.0.0.1 et n’envoient aucun contenu aux modèles ni au réseau. Les accès sont accordés séparément et peuvent être révoqués.",
      steps: [
        "Dans « Paramètres » → « Connexions et accès », ouvrez « Connexions ». Créez une connexion distincte pour chaque agent ou collecteur, choisissez son type, les collections autorisées et une collection d’écriture.",
        "La clé de connexion n’est affichée qu’une fois. Copiez-la dans les paramètres du client ; les archives ne gardent qu’un hachage. Ne donnez pas à un modèle les clés d’un collecteur ni vos fichiers personnels.",
        "Pour un agent, attribuez les projets et bibliothèques autorisés dans sa connexion. L’accès à une discussion ou un contenu précis peut être interdit dans « Actions » ou dans l’aperçu ; le laissez-passer d’archive est délivré pour une requête et une durée limitée.",
        "L’interrupteur « Accès aux modèles » dans l’aperçu d’une discussion, d’un enregistrement de mémoire ou d’une instruction prime sur l’autorisation de collection. Les profils et collecteurs n’ont pas de routes de lecture de l’historique ; un agent ne peut ni modifier ni supprimer d’enregistrements.",
        "Pour un accès depuis un autre appareil du réseau local, activez « Accès des agents par le réseau local », choisissez une adresse IPv4 privée et un port HTTPS, redémarrez les archives et transmettez au client l’adresse, l’empreinte du certificat et la clé. Après restauration d’une sauvegarde, les anciennes connexions sont désactivées."
      ],
      note: "Activer un LLM, envoyer des extraits et effectuer des opérations payantes demandent une action du propriétaire. Les archives ne publient pas de données et ne contactent pas le cloud sans vos paramètres.",
      keywords: ["accès", "confidentialité", "connexions", "agent", "clé", "collections", "https", "réseau local", "autorisations"]
    },
    llm: {
      title: "Modèles de langage (LLM)",
      summary: "Les modèles sont facultatifs. Les archives fonctionnent sans eux, et même un court extrait n’est envoyé qu’après le choix du modèle et votre confirmation.",
      steps: [
        "Ouvrez « Paramètres » → « Modèles de langage » et cliquez sur « Connecter un modèle ». Indiquez le nom, le type d’API, l’adresse de base, l’identifiant du modèle et la clé API.",
        "Cochez les collections, sources et types de données autorisés, puis les tâches : recherche, catégories de discussions, classification des projets et de la mémoire, analyse de la mémoire, analyse d’image ou planifications.",
        "Définissez le contexte, la réponse maximale, les limites de jetons et les tarifs, puis enregistrez. « Tester la connexion » envoie une requête d’essai et consomme la limite de la connexion.",
        "Dans « Recherche », passez à « Avec LLM » et posez une question. Avant l’envoi, les archives affichent le modèle, les collections, les données et le volume maximal ; rien n’est envoyé sans confirmation.",
        "Les tâches et suggestions sont disponibles dans « Paramètres » → « Tâches en cours », ainsi que dans « Projets », « Mémoire » et l’assistant d’organisation. Appliquer une suggestion n’écrase jamais une décision manuelle."
      ],
      note: "Modifier la connexion, les droits ou les limites exige une nouvelle confirmation. En cas d’erreur ou d’arrêt, la tâche se met en pause et peut reprendre depuis la position enregistrée.",
      keywords: ["llm", "modèle", "api", "clé", "limite", "jetons", "recherche avec llm", "planification", "analyse"]
    },
    update: {
      title: "Mise à jour",
      summary: "La nouvelle version s’installe par-dessus le programme précédent sous le même utilisateur Windows. Les archives conservent vos données et l’ancien programme pour un éventuel retour.",
      steps: [
        "Créez une sauvegarde et quittez les archives par l’icône de la zone de notification. Vérifiez que l’ancien programme n’est pas lancé et que les disques des archives et de l’installation précédente sont accessibles.",
        "Lancez l’installateur de la nouvelle version sous le même utilisateur Windows et laissez le dossier du programme inchangé. Vérifiez le dossier de données actives proposé : en cas de doute, choisissez le dossier des archives existant.",
        "Libérez de l’espace : comptez au moins quatre fois la taille du dossier de données actuel plus 2 Gio sur le disque des données, ainsi que de l’espace dans TEMP et près du programme. N’éteignez pas l’ordinateur et ne lancez pas les archives en parallèle.",
        "Attendez la fin. L’installateur copie et vérifie les données, applique les migrations à la copie, conserve l’ancienne version et ne bascule le lancement qu’ensuite.",
        "Ouvrez les archives, vérifiez discussions, pièces jointes, paramètres et sauvegardes, puis créez une nouvelle sauvegarde. Ne pointez jamais l’ancien programme vers la base mise à jour."
      ],
      note: "Les vérifications de mises à jour se trouvent sous « Paramètres » → « À propos ». Le bouton explicite vérifie le dossier des programmes d’installation choisi et le mémorise ; au premier usage, choisissez le dossier. Dans le même panneau, vous pouvez activer volontairement une planification locale (1–720 heures) : une vérification planifiée compare seulement la version et consigne le résultat dans le journal, sans rien télécharger ni installer. Le canal réseau reste désactivé tant qu’une source HTTPS de confiance n’est pas publiée et que la confiance dans la signature n’est pas configurée ; il n’y a ni téléchargement ni installation automatiques depuis le réseau. Lancez le programme d’installation manuellement ; après une interruption, relancez le même programme d’installation et ne supprimez pas les marqueurs ni les dossiers à la main.",
      keywords: ["mise à jour", "installateur", "version", "migration", "retour", "0.9.0", "planification", "journal", "réseau"]
    },
    diagnostics: {
      title: "Diagnostic",
      summary: "L’état des archives, le journal et la vérification des fichiers aident à comprendre ce qui s’est passé sans ouvrir la base à la main.",
      steps: [
        "L’icône « Paramètres » de la barre de gauche indique la couleur de l’état, et la barre inférieure « État des archives et des opérations » affiche le nombre de tâches et de problèmes actifs.",
        "Dans « Paramètres » → « À propos », cliquez sur « État ». Une fenêtre montre la version, les problèmes actuels et le journal des échecs de la session ; le journal peut être copié ou enregistré dans un fichier.",
        "Dans « Paramètres » → « Stockage », cliquez sur « Vérifier les fichiers des archives » pour contrôler les sommes de contrôle des originaux. Le résultat indique le nombre de fichiers vérifiés, absents et endommagés.",
        "Le journal à droite de « Paramètres » contient les événements d’import, les conflits, les changements d’état et les actions du propriétaire. Trouvez un événement, lisez la cause et l’action possible, puis cliquez sur « Aller à la section ».",
        "En cas d’erreur de la base ou du service, redémarrez l’application par la zone de notification. Si le problème revient, enregistrez le journal et l’état ; ne supprimez pas les dossiers ni les fichiers de service à la main."
      ],
      note: "La vérification des fichiers et la restauration ne remplacent pas une sauvegarde. Le diagnostic n’envoie aucune donnée à l’extérieur.",
      keywords: ["diagnostic", "état", "journal", "vérifier les fichiers", "erreur", "sommes de contrôle", "version"]
    }
  }
};
