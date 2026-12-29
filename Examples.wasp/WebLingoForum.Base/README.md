# WebLingo Forum Base

The shared base installation for discussion forums written in WASP (`Documents/weblingo-forum.md`), supporting SQLite, SQL Server, MySQL, and PostgreSQL. It is not served directly as a site: each forum lives in its own sibling folder whose `site/wasp.config` sets `"base": "../../WebLingoForum.Base/site"`, gives its own database and uploads folder, and overrides only the look, texts, pages, or plugins it wants to change.

Two complete example forums in this repository run from this single shared base:

- [`../WebLingoForum`](../WebLingoForum/README.md) — classic light-blue table layout (minimal overlay using the base look directly).
- [`../WebLingoForum2`](../WebLingoForum2/README.md) — dark editorial sidebar-and-cards layout with custom texts, plugin hooks, and a custom `/guidelines` page.

```text
WebLingoForum.Base/
  setup/
    installer.wlg     shared DB & uploads installer for any forum
    setup.wlg         direct CLI setup for new forums over this base
    copy-editor.wlg   copies MarkdownEditor.Web into site/js/
  site/               shared WASP base root (no data/ or web.config)
    index.wasp, board.wasp, topic.wasp, search.wasp
    avatar.wlg, attachment.wlg, logo.wlg
    account/, admin/, members/, messages/, mod/, post/
    lib/              forum logic, SQL/schema, settings, texts, hooks
    layouts/, includes/, components/, css/, js/, texts/, plugins/
  tests/              unit tests for shared modules (weblingo test)
```

## Running the Shared Module Tests

From `Examples.wasp/WebLingoForum.Base/tests`:

```bash
weblingo test accounts-tests.wlg administration-tests.wlg \
  hooks-tests.wlg mail-tests.wlg markdown-tests.wlg \
  messages-tests.wlg moderation-tests.wlg schema-tests.wlg \
  search-tests.wlg sql-tests.wlg texts-tests.wlg \
  uploads-tests.wlg users-tests.wlg views-tests.wlg \
  writing-tests.wlg
```

## Creating Another Forum Over This Base

Create a sibling folder (for example `MyForum/`) with `data/`, `setup/`, and `site/wasp.config` naming `"base": "../../WebLingoForum.Base/site"` plus its own `"databases"` and `"files"` entries. Initialize its database with `weblingo run ../WebLingoForum.Base/setup/setup.wlg database=sqlite:data/forum.db uploads=data/uploads` (or import `installer.wlg` in `MyForum/setup/setup.wlg` to seed custom settings and starter boards), then serve `MyForum/site` with `wasp serve`.
