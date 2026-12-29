# Web Lingo Forum 2

A second, independently themed discussion forum hosted from the **exact same** [`WebLingoForum.Base`](../WebLingoForum.Base/README.md) installation as [`WebLingoForum`](../WebLingoForum/README.md). It demonstrates how WASP's `"base"` overlay (`Documents/wasp-user-manual.md`, section 14) lets multiple forums share one codebase while looking and feeling completely different.

## How It Differs From WebLingo Forum

All 22 logic modules (`lib/`), account flows, posting/editing forms, Markdown WYSIWYG editor, private messages, search, moderation tools, uploads, and administration pages are inherited untouched from `WebLingoForum.Base`. This site overrides only its presentation, copy, seed data, and extensions:

```text
WebLingoForum2/
  setup/
    weblingo.config           Forum 2's own DB ("sqlite:../data/forum.db")
    setup.wlg                 seeds name, dark palette, & starter boards
  data/                       outside site/, gitignored: DB & uploads/
  site/                       wasp's root for Web Lingo Forum 2
    wasp.config               base: "../../WebLingoForum.Base/site"
    web.config                IIS configuration
    layouts/main.wasp         two-column sidebar + stage with search bar
    includes/header.wasp      navigation rail, F2 monogram, account card
    includes/crumbs.wasp      slash breadcrumb bar
    includes/footer.wasp      dark footer with quick links
    index.wasp                hero banner + responsive board card grid
    board.wasp                board banner + stacked discussion feed
    components/board-row.wasp elevated board cards with stat pills
    components/topic-row.wasp discussion cards with status indicators
    components/post.wasp      top-header post cards with round avatars
    css/custom.css            dark obsidian/amber editorial theme
    texts/custom.wlg          custom titles, buttons, and footer text
    plugins/index.wlg         enables the forum2 plugin
    plugins/forum2.wlg        :rocket:/:spark:, Guidelines link, logging
    guidelines.wasp           custom /guidelines page in Forum 2 layout
```

## Running Both Forums Side by Side

Initialize both forums' databases and serve them on two ports at the same time from the repository root:

```bash
cd Examples.wasp/WebLingoForum/setup
weblingo run setup.wlg name=Anna email=anna@example.com
cd ../../WebLingoForum2/setup
weblingo run setup.wlg name=Anna email=anna@example.com
cd ../../..
wasp serve --root Examples.wasp/WebLingoForum/site --port 8080
wasp serve --root Examples.wasp/WebLingoForum2/site --port 8081
```

Open <http://localhost:8080/> (classic light-blue `WebLingo Forum`) and <http://localhost:8081/> (dark editorial `Web Lingo Forum 2`). Both share `WebLingoForum.Base/site`, and any edit to a file in the base automatically reloads both sites, while each forum's database, uploads, sessions, theme, and plugins remain completely isolated.
