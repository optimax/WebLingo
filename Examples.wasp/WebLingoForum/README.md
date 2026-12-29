# WebLingo Forum

A classic light-blue discussion forum hosted over the shared [`WebLingoForum.Base`](../WebLingoForum.Base/README.md) installation (`Documents/weblingo-forum.md`). Its `site/wasp.config` points `"base"` at `../../WebLingoForum.Base/site`, while keeping its own database, uploads folder, and IIS `web.config` here — showing how minimal a forum site is when it uses the shared base's default look directly. For a second, visually distinct forum hosted from the exact same base, see [`../WebLingoForum2`](../WebLingoForum2/README.md).

```text
WebLingoForum/
  setup/
    weblingo.config   forum database ("forum": "sqlite:../data/forum.db")
    setup.wlg         calls WebLingoForum.Base/setup/installer.wlg
  data/               outside site/, gitignored: forum.db and uploads/
  site/               wasp's root for WebLingo Forum
    wasp.config       base: "../../WebLingoForum.Base/site", DB & files
    web.config        IIS configuration
```

## Running Locally

From the repository root, create the database first, then serve the site (with `weblingo`/`wasp` installed, or via `dotnet run`):

```bash
cd Examples.wasp/WebLingoForum/setup
weblingo run setup.wlg
cd ../../..
wasp serve --root Examples.wasp/WebLingoForum/site --port 8080
```

Open <http://localhost:8080/>. You can run [`WebLingoForum2`](../WebLingoForum2/README.md) at the same time on `--port 8081` — both share `WebLingoForum.Base` with completely separate databases, uploads, sessions, and themes.

`setup.wlg` prompts for the first administrator's name, email, and password unless passed as parameters (`name=Anna email=anna@example.com`). Running it again upgrades an older schema or leaves a current database untouched.

## Mail, Databases, and Deployment

- **Mail:** Add a `"mail"` section to `site/wasp.config` (`Documents/setting-up-email.md`). Without one, failed mails are logged and recorded under `/admin/sent`.
- **Other databases:** Point `"databases": { "forum": "..." }` in both `setup/weblingo.config` and `site/wasp.config` at SQL Server (`sqlserver:...`), MySQL (`mysql:...`), or PostgreSQL (`postgresql:...`), then run `setup/setup.wlg`. Under IIS or multi-process hosting, add `"sessions": { "store": "database", "database": "forum" }` and run `wasp sessions create --root site`.
- **Under IIS:** Copy `WebLingoForum.Base` once on the server (for example `C:\WWW\WebLingoForum.Base`) and each forum site beside it (`C:\WWW\WebLingoForum`, `C:\WWW\WebLingoForum2`), pointing each site's `wasp.config` `"base"` to `C:/WWW/WebLingoForum.Base/site`. Run `setup/setup.wlg` for each forum and register each site with `Scripts/add-wasp-site.wlg` (`writable=C:\WWW\WebLingoForum\data`).
- **Behind nginx or Apache (FastCGI):** Run `wasp fastcgi --root /srv/WebLingoForum/site --port 9000` with `client_max_body_size 12m;` in nginx for post attachments.
- **Load benchmark:** Run `WebLingo.Benchmarks --load --site forum --url http://localhost:8080/`.
