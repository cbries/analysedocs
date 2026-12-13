# Veröffentlichung und Social Media

## GitHub-Repository

- **Name:** `analysedocs`
- **Beschreibung:** Local AI-powered document analysis and archiving, with photo and video organization.
- **Website:** `https://analysedocs.dev/` (nach Einrichtung von GitHub Pages und der Domain)
- **Topics:** `document-management`, `document-analysis`, `ollama`, `self-hosted`, `dotnet`, `photo-management`, `privacy`
- **Social preview:** [social-preview.png](social-preview.png) in GitHub unter Settings → General → Social preview hochladen. Open Graph und X/Twitter sind auf der Website vorbereitet.

## Beitrag auf Deutsch

> Dokumente, Fotos und Videos lokal organisieren: AnalyseDocs schlägt mit Ollama Dokumentdaten und Kategorien vor, erstellt einen überprüfbaren Archivplan und bietet eine Mediengalerie. Selbst gehostet und Open Source. KI-Vorschläge bitte immer prüfen.
>
> https://github.com/cbries/analysedocs
>
> #SelfHosted #Ollama #OpenSource

## English post

> Organize documents, photos and videos locally with AnalyseDocs. Review AI-assisted document suggestions before archiving and browse your media in a self-hosted gallery. Open source; always review AI output.
>
> https://github.com/cbries/analysedocs
>
> #SelfHosted #Ollama #OpenSource

## GitHub Pages

Den Inhalt auf den späteren Default-Branch `main` bringen und unter Settings → Pages als Quelle
**GitHub Actions** auswählen. Der Workflow `.github/workflows/pages.yml` veröffentlicht `docs/`;
er kann auch manuell gestartet werden. Unter Settings → Pages `analysedocs.dev` als eigene Domain
eintragen und beim DNS-Anbieter auf GitHub Pages verweisen. `docs/CNAME` enthält die Domain;
die Datei allein aktiviert weder Pages noch DNS. HTTPS aktivieren, sobald GitHub dies anbietet.
