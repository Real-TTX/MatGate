# MatUi, copied

The style sheets of the toolkit MatUi (repository Real-TTX/MatDesign, `src/MatUi/wwwroot/css`), copied unchanged: 0.18.1 with the
density "compact" of 2026-12-22 (commit a1cd0ae). Do not edit them here; update by copying them again.

`MatUiStyles.cs` joins them with `../matgate.css` into the one style sheet every page links. What is MatGate's own is in `matgate.css`
and in the page frame (`HtmlViews.Layout`), never in these files. MatUi's script is not used: menus, dialogs and tabs are worked by
MatGate's own (they have to keep a remote session alive), in MatUi's markup.
