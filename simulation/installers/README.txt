Optionnel : déposer ici googlechromestandaloneenterprise64.msi (ou tout .msi Chrome).
Le scénario Chrome l'utilise en priorité ; sinon il télécharge le MSI entreprise depuis dl.google.com.
Idem pour les applications client de scenarios\chrome.json ("apps") : un installeur dont le nom
correspond au "pattern" de l'application est utilisé à la place du téléchargement.
Ce dossier est ignoré par git (sauf ce fichier).
