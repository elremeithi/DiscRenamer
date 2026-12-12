# DiscRenamer

A Windows app that renames DVD/Blu-ray rips and their covers to

    YYYYMMDD CODE - english name japanese name XXXXp.ext

It also downloads the largest cover it can find, stitching the back and front side by side into one landscape image when both are available.

## Run

Double-click `app\DiscRenamer.exe`. You need the .NET 8 Desktop Runtime, which is already on this PC. Keep `names.csv` in the same folder as the exe.

1. **Folder...**, then **Scan**. Network paths such as `\\s71\myfolders\...` work. Scan does all the finding: release codes, dates, names and covers. **Apply** only renames, moves and saves what the table shows.
2. Check the table:
   - **Every title is ticked** after a scan, yellow ones included.
   - **Yellow rows** aren't fully confirmed: a name or the date isn't backed by two sources, something is missing, or a check flagged it. Look at them before applying, or untick them. A row still missing a date (YYYYMMDD), a name or a resolution is skipped at Apply until you fill it in. English names you type are remembered in `names.csv`.
   - **Copies of one title:** when several files have the same release code (and suffix) in one folder, or anywhere when merging into the top folder, the biggest is the main one. The others get `dup` and their resolution at the end of the name, plus a number if needed: `… 720p dup720.mp4`, `… 720p dup720-2.mkv`. A file that's already renamed stays the main one. The Note column shows the sizes.
   - **No release code in the name:** a file named `name - title` (`風友セリーヌ - Eight.avi`, `Celine Kazetomo - Megami No Sugao.avi`) is searched on the web by name and title, and the code mentioned most often is used (`EIGHT-113D`, `EVDV-52037`). A romaji name is first matched to the Japanese one, since titles are listed in Japanese. The release must list the same person, or the file is left alone. These rows are yellow, with a note to check.
   - **Cover column:** what the scan found online (`found: back+front stitched 998x712 (neowing)`, `none found online`, `replace with bigger: …`). Apply saves exactly that. If you change a row's code, its cover is searched again at Apply.
   - **Grey rows** are left alone: they have no release code, or they're already renamed and already have a cover.
   - **Suffix**: `sample`, `special` or `enhanced` is added when the file name or a small file size suggests it. Clear the cell if that's wrong. If two files would still get the same name, the row is unticked until you give one of them a suffix.
   - **Aiarty:** when the old name contains `aiarty` (an Aiarty-upscaled copy), it's kept at the very end of the new name, as written: `TSDS-43099_aiarty-ahq12-2x.mp4` → `… 1080p aiarty.mp4`. Its cover gets the same name. An Aiarty copy isn't treated as a duplicate of the original.
   - **Show best cover for selected row** previews the cover the app would save.
3. Options:
   - **Download missing covers** (on by default): searched during the scan, saved at Apply. Set this before you scan.
   - **Replace smaller existing covers**: the old cover is kept in `_replaced-covers\`.
   - **Folders:**
     - **Merge everything into the top folder and delete empty folders** (default): every file, including ones that weren't renamed, is moved into the folder you scanned. DVD/Blu-ray folders move up whole. Undo puts everything back.
       - **Which folders are removed:** only folders that this run emptied. A folder that was already empty before you pressed Apply (`pics\`, `B1\A9\` …), or that held only Thumbs.db, desktop.ini or internet shortcuts, is kept as it is, together with those files. So is any folder that still contains one of those after the move.
     - **Keep folders as they are**: each file is renamed where it is.
4. **Apply ticked rows** asks you to confirm first.

Files that are already renamed but have no cover get a cover search too.

**Which picture is the cover:** the DVD cover is always the main picture, for a video and for pictures without a video. The rest are numbered after it.
- **Order:** full jacket (back + front side by side) or front cover first, then the back cover, then other pictures, then screenshot sheets / trickplay contact sheets. Within each kind, the biggest comes first.
- **From the name:** words like `screenshots`, `thumbs`, `caps`, `back`, `front`, `cover`, `jacket`, DMM's `…pl` (full jacket) / `…ps` (front), and a `b` or `f` right after the code (`ENFD-5393b`).
- **From the picture:** a contact sheet is a grid of frames split by plain lines across the whole width and height, so it's never taken as the cover, even when it's the biggest picture. Otherwise a wide picture is a jacket and a tall one a front cover.
- **Pictures renamed earlier:** a scan also checks pictures that are already named (`… 480p.jpg`, `… 480p_1.jpg` …). If a screenshot sheet has the main name and the cover is one of the numbered ones, they swap names so the cover is first; other pictures move up or down to make room. These rows show as `reorder`. Sets already in order are left alone, and undo swaps them back.
- **Downloaded covers:** when a shop has the front and back as two files, they're joined into one jacket, back on the left and front on the right, like the ready-made jackets.

**Pictures without a video:** covers or screenshots whose release code has no video in the folder (e.g. `ENFD-5393.jpg`, `ENFD-5393s.jpg`, or DMM's own `enfd5393pl.jpg`) are looked up like any title. Switch this off on the main window with **Pictures without a video: rename and move into a folder of their own** (on by default), or `--no-picture-folders` on the command line.
- **Where they go:** at Apply they move into a new folder named like the release, `20120720 ENFD-5393 - aya takigawa 滝川綾\`. The folder is created next to the pictures, or in the top folder when merging.
- **Their names:** the DVD cover is named like the folder; the others get `_1`, `_2` … in the order below (there's no resolution in these names, since there's no video).
- **Later merges:** these folders are kept whole, like DVD folders. Undo moves the pictures back and removes the folder.

## Where it looks, in order

| # | Source | What it provides |
|---|---|---|
| 1 | neowing.co.jp | Date, Japanese cast, English cast, genre tags, large front + back images |
| 2 | cdjapan.co.jp | Date, English cast names, front + back images |
| 2b | books.rakuten.co.jp (Rakuten Books) | Date, Japanese cast, barcode, front cover (only results whose code matches exactly) |
| 2c | 7net.omni7.jp (Seven Net Shopping) | Japanese cast (from the "名前／タイトル" product title), full release date |
| 2d | auctions.yahoo.co.jp (ended listings) | Sellers' listing titles with the exact code: confirm the performer, sometimes the date |
| 3 | DMM / FANZA affiliate API (optional, **Settings...**) | Date, cast and genre for titles the shops don't sell, such as adult labels |
| 4 | file.i-one.tv | Line Communications' own front covers (LC* codes) |
| 5 | pics.dmm.com / pics.dmm.co.jp | Ready-made full jacket (back + spine + front) for almost every idol/adult disc |
| 6 | ja.wikipedia.org | Release date from the performer's filmography, when only the title is known |
| 7 | Web search (last resort): Yahoo! JAPAN → your SearXNG → Bing. Each can be switched on or off, and the SearXNG address changed, in **Settings...** | Date and cast, or a missing half of a name, when everything above failed |
| 8 | the old file name | Japanese/English names already written in it (the row says so) |
| 9 | names.csv | Your own Japanese ↔ English name list (also fills a missing Japanese name from a known English one) |

New releases:
- **How it finds them:** nothing is cached between runs, so every scan asks the sites fresh. Neowing lists titles before release day, so even pre-order titles get a date, names and a full-size stitched cover.
- **Listings without a cast list:** the English name is read from the page keywords and the Japanese name from the page title.
- **Too new for any shop:** the web search fills in what it can, and the row stays unticked for you to check.

How the web search works:
- **What it reads:** only the search engine's own results page. It never opens the result links, which for adult titles are mostly piracy sites.
- **What it keeps:** only labelled values (`発売日`, `Release Date`, `女優`, `出演`, `Cast`, …) close to a mention of the code. A posting date next to a result isn't used.
- **Your check:** rows that got anything from search stay **unticked**, with a note such as `web search (date from 1 snippet(s))`. Confirm the values and tick the row yourself. If two values tie, nothing is filled in.
- **Speed:** it waits 2 seconds between searches so the engines don't block it.

Notes:
- The DMM API (source 3) needs your own free API ID and affiliate ID from affiliate.dmm.com. Without them it's skipped. It hasn't been tested, because no key was available.
- English names are checked in this order: `names.csv`, then Neowing, then CDJapan, then the old file name.
- **Cover choice:**
  1. The stitched back+front image, if it's at least as wide as DMM's full jacket.
  2. Otherwise DMM's full jacket.
  3. Otherwise the largest single front image.
- **Resolution:** read with ffprobe (from PATH, WinGet or next to the exe), otherwise from Windows' own video metadata.

## How it decides (built-in rules, no AI service)

- **2-source check:** a title is only shown white (not yellow) when each performer's **Japanese and English name** are each backed by at least **two separate sources**, and the **date** by a shop or two websites.
  - **What counts as a source:** Neowing, CDJapan, the DMM API, each separate website in the search results, the file name, the folder name, and your names list (for the English name).
  - **One source only:** for a file with just a release code, the app keeps searching until a second source agrees. If none does, the row stays yellow and says so.
  - **The Note column** lists what backs each name, for example `寺田安裕香 [suruga-ya.jp, xasiat.com] / ayuka terada [suruga-ya.jp, yesasia.com]`.
  - **Japanese names** must be written in Japanese script. A performer credited only in Latin letters (such as "Himari") stays unticked for you to fill in.
  - **New titles:** search results change from scan to scan, so a brand-new title can be confirmed in one scan and not the next.

- **Evidence scoring for web search:** every clue near the release code adds points to a candidate.
  - Japanese shop labels such as `発売日` or `出演者`: 3 points.
  - A date followed by `発売`: 2 points.
  - An English name and a Japanese name side by side (`OME-247 Ayuka Terada 寺田安裕香`): 2 points, which also links the two halves of the name.
  - English labels such as `Release Date`: 1 point. Video sites often use this label for their upload date.
  - The highest score wins unless a rival ties it. The Note column says whether the evidence was **strong** or **weak**.
- **Other spellings are kept:** when a shop, a website, the local AI, the old file name or its folder spells the same English name another way ("yuuki mita" for "yuki mita", "satou" for "sato"), the new name keeps both: `20251210 LCDV-41389 - yuki mita (yuuki mita) 三田悠貴 1080p.mp4`. Nothing that was known is lost, and the file can be found by either spelling. This is done for single-performer titles only.
- **Filters:** label, shop and genre words (アイドルワン, グラビア, "hd", "mp4" …) are never taken as names.
- **Learning within a scan:** if one title pairs 寺田安裕香 with "ayuka terada", other titles that only found one half get the other filled in.
- **Learning across scans:** names you apply are saved in `names.csv` and used next time.
- **Folder hints:** a folder named after a performer fills in a name when nothing else is found. If the web data names someone else, the row is flagged instead. For example, GUILD-013 in the "Ayuka Terada" folder is actually 山口沙紀.
- **Select all:** the checkbox in the Apply column header ticks or unticks every row.

## Optional: local AI model

In **Settings...** → **Local AI model**, choose when it's used with **Use it**:
- **For every unsure result** (default): asked whenever the search evidence for a date or name is weak or missing.
- **For every title**: every title gets a web search and goes to the AI, even ones the shops already know.
  - **Missing values:** the AI decides every date or name the shops didn't give, even when the search rules found a clear winner. Its answer still has to appear in the snippets.
  - **Shop values:** the AI gives a second opinion. The Note column says `local AI agrees on date, Japanese name …`. If it read a different date or name in the snippets, the row is left unticked with `local AI read … - check`. Spelling variants of the same romanized name ("yuuki" / "yuki", "satou" / "satoh" / "sato") count as agreeing.
  - **Speed:** slower, because every title needs a search (2 seconds apart) and an AI answer.
- **When a search engine is rate-limiting**: used only while an engine answers "too many requests" or shows a robot check.
- **Off**

Then set up the connection:
- **API style:** **Ollama**, or **OpenAI-compatible** for LM Studio, llama.cpp, vLLM and the like.
- **Server address:** for example `http://localhost:11434` for Ollama, or `http://localhost:1234/v1` for LM Studio.
- **Model:** `qwen3.5:9b` by default (6.1 GB, fits a 12–16 GB graphics card). Qwen models read Japanese well. Settings that still name the earlier default, `qwen2.5:7b`, move to it automatically. Its "thinking" step is switched off, since it only has to copy facts out of snippets.

**Test connection** lists the models on your server and checks that the one you named is there.

How it's used:
- **Only as a last step,** for a date or name the search scorer couldn't settle (weak or missing evidence). Titles the shops know never reach it, unless you chose **For every title**.
- **Rate limits:** an engine that rate-limits the app is skipped for 15 minutes, and the Note column says so. With the default mode, that's what switches the AI on, using the snippets from the engines that still answer. If every engine is limited there are no snippets, and the note says to try again later.
- **AI server down:** if the server can't be reached, the app notes it once and skips the AI for the rest of that scan.
- **It reads only the search snippets** the app already collected. It's told not to use outside knowledge.
- **Every answer is checked against those snippets.** The date must appear in them, and so must the Japanese name and every word of the English name. Anything else is ignored, and the Note column says so. This stops the model from inventing names.
- **Rows it helped with stay unticked** for you to confirm, and their Sources column shows `local AI`.

The snippets are sent to whatever server address you enter. With a local address they never leave your PC.

## DVD, Blu-ray and ISO

- **DVD / Blu-ray folders:** a folder holding a `VIDEO_TS` or `BDMV` structure is one title, shown as `disc` in the table.
  - **The folder** is renamed (`YYYYMMDD CODE - names 480p`). Nothing inside `VIDEO_TS`/`BDMV` is renamed, moved or deleted, including empty `AUDIO_TS` folders.
  - **The release code** comes from the folder name, or else its parent folder's.
  - **The resolution** comes from the largest VOB (DVD) or M2TS (Blu-ray).
  - **Covers** go inside the disc folder, named like the folder.
  - **Merge mode** moves disc folders into the top folder whole.
- **ISO images** are handled like any video file and renamed with their cover next to them.
  - **DVD ISOs:** the resolution is read straight from the image (NTSC → 480p, PAL → 576p), without mounting it.
  - **Blu-ray ISOs:** these can't be read that way, so their row asks you for the resolution.

## Logs and undo

- Every Apply writes `_renamer-log-<date-time>.csv` in the folder you scanned.
- **Undo from log...** puts files back, deletes covers it added and restores replaced covers. It also accepts the earlier `_rename-log`, `_move-log` and `_cover-log` files.
- `_catalog.csv` collects code, date, names, resolution, genre and sources for everything renamed.

## Command line (no window)

    DiscRenamer.exe --preview "<folder>" "<report.csv>"     scan only, writes what would happen
    DiscRenamer.exe --apply   "<folder>" "<report.txt>" [--flatten] [--upgrade] [--no-covers] [--no-picture-folders]
    DiscRenamer.exe --undo    "<log.csv>" "<report.txt>"
    DiscRenamer.exe --cover   CODE "<out.jpg>"              save the best cover for one code

## Rebuild

    cd src
    dotnet publish -c Release        (outputs to E:\apps\claude\DiscRenamer\)
