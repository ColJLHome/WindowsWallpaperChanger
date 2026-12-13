# WallpaperChanger performance audit

13 December 2026 · Baseline `7f1bef2` · Windows, .NET 10 Release

## Implementation and retest

The revised converter encodes the decoded RGB pixels through a metadata-free bitmap view. Local files are streamed. Network transfers can overlap, with one full-resolution conversion at a time. Colour-tagged, transparent and rotated PNGs retain the existing draw path. Images keep their full resolution and JPEG quality 95. Exact-size opaque RGB images can also bypass resampling in Span mode.

| Workload, two 4K PNGs | Baseline CPU | Revised CPU | Baseline peak working set | Revised peak working set |
| --- | ---: | ---: | ---: | ---: |
| Local per-monitor preparation | 360 ms | 204 ms | 180 MiB | 65 MiB |
| Mapped share per-monitor preparation | 380 ms | 206 ms | 192 MiB | 129 MiB |
| Local spanned composite | 361 ms | 214 ms | 169 MiB | 120 MiB |

These are **app preparation measurements**. Each row used the same two images for both builds, with two fresh processes per build in alternating order and one warm-up pair per process. Each build processed 20 measured local pairs, six mapped-share pairs and ten spanned pairs. The local and share rows used different pairs. The share test used recently read files, so it does not represent cold network latency. Both builds wrote and cleaned up staged files. Neither called Windows to change the desktop. Explorer, foreground frame time and full-system savings remain unmeasured for the revised build.

The scanner now checks PNG dimensions without reading the whole image, validates failed decodes on subsequent scans, and skips generated thumbnail subdirectories by default. In a repeated, uncatalogued local size check of two 4K PNGs, elapsed time fell from 9.1 to 0.8 ms per scan. This measures a small warm filesystem workload. The catalog already avoided reading unchanged images.

The tray schedules work against deadlines, adapts the preparation lead to observed duration, delays manual refreshes until after selection, and rechecks visibility before a scheduled apply. Cancellation and per-monitor reuse reduce wasted preparation. The settings countdown repaints its own strip and unchanged thumbnails are retained. The app still uses the hybrid accent strategy.

An isolated harness with simulated desktop and accent calls verified startup, deadlines, full and partial fullscreen coverage, keeping prepared files on uncovered displays, lock and wake, cancellation, Span transitions and a disabled collection. The shipped self-tests also exercise image conversion, scan deadlines, thumbnail exclusion and damaged-image recovery. A separate experiment with anonymous memory-mapped network buffers did not provide a consistent benefit and was dropped.

## Original investigation

The remaining sections describe the baseline and exploratory experiments before implementation. The prototype that saved a source bitmap directly was replaced with the pixel-only approach above.

## What to change first

**Reduce the cost of preparing opaque PNGs, then limit how many are decoded at once.** On this desktop, the app spent 94% of its sampled CPU time in the short bursts around wallpaper changes. In an isolated two-image test, bypassing a redundant full-size draw cut staging CPU by 40%. Preparing one image at a time with the existing converter cut peak working set by 44% and produced the same output by construction.

Explorer accounted for about 62% of the combined app and Explorer CPU in the live sample. That limits what a faster converter can achieve on its own. At the measured split, a 40% reduction in *all* app CPU would save about 15% of the combined total. This is an illustration of the ceiling for that specific improvement. The end-to-end saving needs a live A/B test.

This review left the running app, source code, settings and Windows personalisation unchanged. All experimental builds ran separately and stopped before applying any image to Windows.

## Where the time goes

The active configuration used two 3840 × 2160 monitors, Fit, a 30-second interval, hourly accent updates, no input wait, and one enabled mapped network folder. Both minimum size thresholds were 50%. The tray process ran at Idle priority.

| Live observation | Result |
| --- | ---: |
| App CPU in 310 seconds | 3.03 CPU seconds |
| App CPU inside ten three-second rotation windows | 2.86 CPU seconds |
| Median time between staging bursts | 31.0 s |
| Mean app CPU per matched rotation | 288 ms |
| Mean Explorer CPU per matched rotation | 474 ms |
| Mean combined CPU per matched rotation | 762 ms |
| Median app reads / writes per burst | 11.0 / 2.1 MiB |
| Sampled app working set, median / maximum | 103 / 217 MiB |
| Sampled app private memory, median / maximum | 44 / 185 MiB |

CPU time adds work across cores. The app averaged about 1% of one core, concentrated into brief bursts. The process I/O counters include cached I/O. They do not establish physical disk writes or network traffic.

### What actually happens at a change

1. [TrayApplication](../TrayApplication.cs#L361) checks fullscreen coverage and input, reserves the paths on protected monitors, and validates any prepared selection. Settings, display layout, fit, background, mode and collection membership affect reuse.
2. With the current accent policy, Windows normally receives a local JPEG for each monitor, primary last. [WallpaperStaging](../WallpaperStaging.cs#L29) passes local JPEGs through, copies network JPEGs, and converts other formats. All 64 files in the initial staging sample came from PNGs. The desktop queries confirmed two distinct staged files per observed change.
3. [PrepareAhead](../TrayApplication.cs#L549) has a fixed 30-second lead. Here it becomes eligible immediately after each change and starts on the next timer tick. Explorer processes the current pair, then the app reads and converts the next pair roughly a second later. At display time the JPEGs were about 30 seconds old.
4. Automatic accent following on multiple displays instead uses a [spanned composite](../TrayApplication.cs#L465) to limit Windows re-theming. A partial change can also stay spanned to protect covered displays. The current two-screen canvas alone requires roughly 47.5 MiB at 24 bits per pixel, before source decodes and encoder buffers.

The current hybrid strategy is worth keeping. Prior [December tests](../PERFORMANCE-HANDOFF.txt) found that handing Windows two PNGs directly cost much more Explorer CPU than supplying JPEGs. In the earlier network runs, median combined CPU was about 0.65 s with a fixed accent, 2.57 s when an hourly update was forced due, and 3.78 s with automatic following. Those are historical measurements of different accent behaviours. The hourly cost occurs only when an update is due. Switching from hourly to fixed offers little benefit for ordinary swaps.

## Isolated staging experiment

Two opaque, unrotated 3840 × 2160 RGB PNGs totalling 20.1 MiB were copied once to temporary local storage. A separate Release process called [PrepareForWindowsAsync](../WallpaperStaging.cs#L29) for both, including reads, JPEG quality 95, sidecars and cleanup. Each configuration ran in two fresh processes in reverse order on the second pass, with one warm-up pair and ten measured pairs per process. Figures are means across the two runs. Peak working set includes process startup and warm-up.

| Two 4K images | CPU / pair | Elapsed / pair | Peak working set |
| --- | ---: | ---: | ---: |
| Current converter, parallel | 411 ms | 364 ms | 237 MiB |
| Current converter, sequential | 377 ms | 374 ms | 133 MiB |
| Direct JPEG encode, parallel | 248 ms | 135 ms | 170 MiB |
| Direct JPEG encode, sequential | 238 ms | 228 ms | 90 MiB |

**Lowest-risk change.** Process one full-resolution conversion at a time during advance preparation. The baseline sequential run added about 10 ms of local elapsed time per pair while saving about 104 MiB at peak. Keep network reads independently bounded. The test serialized both reads and conversion on local storage, so serializing slow network reads needs separate validation. For manual changes compare responsiveness before applying the same limit.

**Largest measured CPU opportunity.** [WallpaperComposer.Transcode](../WallpaperComposer.cs#L53) decodes an image, allocates a second full-size bitmap, clears it, draws at 1:1 and encodes. The prototype passed the decoded bitmap directly to the existing JPEG encoder for 24-bit RGB images without an orientation tag. Start with opaque RGB PNGs only. Keep the existing route for alpha, indexed colour, orientation, colour profiles and uncertain formats. No resizing or lower JPEG quality was required.

**Fidelity caveat.** On four 4K and four 1080p PNGs the direct JPEGs differed from the existing output. Mean absolute RGB channel error against the source improved from 1.16 to 1.08 on a 0–255 scale, averaged equally across images. Individual channel values differed between outputs by as much as 52. Direct saving also introduced an APP1 metadata segment. Check colour management, metadata retention, sharp edges and the final Windows-rendered image before shipping. If identical output is mandatory, use the sequential baseline first. Skipping only the background clear on these opaque images preserved all eight files byte for byte and saved much less CPU.

**Memory still worth addressing.** Managed allocations stayed near 20.2 MiB per pair in all four runs. [ReadAsync](../WallpaperStaging.cs#L101) materialises every compressed file as a byte array. Test direct local streams and bounded reusable buffers separately. Keep a blocked network stream away from the renderer and UI. Do not extend a source file lock across the 30-second lead.

## Other opportunities in priority order

### 1. Separate preparation from the visible swap

For short intervals, start advance preparation closer to the next due time. Base the lead on recent preparation durations with a safety margin, retaining extra lead for slow shares and avoiding a tight retry loop. Keep the prepared-result check at commit time. This can spread out load and reduce stale work. Timing alone saves no CPU. Preserve the current input and per-monitor fullscreen rules.

On the [direct path](../TrayApplication.cs#L419), compute the final set of successful, uncovered targets before setting Fit or touching the accent. If all preparations fail or every target becomes covered, there should be no desktop mutation. Guard the transition from Span when a partial failure would disturb another display. Recheck visibility after async preparation for scheduled changes in both paths. The current [StillCurrent](../TrayApplication.cs#L598) checks settings and topology but misses a lock or display-off event during preparation.

[Discard](../TrayApplication.cs#L591) cleans up completed work without stopping it. Cancel stale jobs when settings, layout or coverage invalidate them, with checks between reads, draws and encoding. Preserve cleanup for late reads and never delete a file already handed to Windows. A failed advance job can currently trigger a second attempt at commit. Bound retries when a share is unavailable. Test a disconnect, a game moving between screens, a lock during a read, and deletion during preparation.

### 2. Cut network scan work

- **Read only enough to identify dimensions.** In a counting-stream test of [ReadDimensions](../FolderScanner.cs#L197), each of six PNGs consumed the full file plus 172 bytes of repeated reads. Each staged JPEG required 4,268 bytes. The catalog already bypasses unchanged files. For new or modified PNGs, try reading the signature and validated IHDR chunk first with safe length, CRC and dimension checks. Fall back to the decoder on uncertainty. A valid header cannot guarantee a decodable image. Preserve unreadable-image diagnostics, quarantine failed revisions and retry after a file changes.
- **Exclude generated thumbnails selectively.** A later catalog snapshot contained 1,420 originals and 1,420 JPEGs in `.imageviewer-thumbnails` under the enabled root. Every thumbnail was at most 512 × 288, below the active threshold. A configurable directory exclusion could halve candidate entries here. Disabling recursion would also lose 317 originals. Preserve explicitly selected roots and avoid silently archiving excluded subtrees. The two disabled roots were outside the active scan.
- **Keep scans away from manual swaps.** [RequestChange](../TrayApplication.cs#L249) expires every completed scan before rotation. Use the last valid snapshot first, refresh after success, and refresh immediately with a bounded retry if there are insufficient or missing images. Keep discovery of new files. For recursive scans, test one enumeration of files and directories using returned attributes in place of two listings and an attribute query per child. Preserve reparse-point handling and inaccessible-folder reporting.
- **Avoid unnecessary snapshot work.** [FolderScanProgress](../FolderScanProgress.cs#L82) copies candidates and builds diagnostics under a lock, including drive mapping and identity queries. A snapshot of 1,414 candidates allocated about 185 KB. Move diagnostic lookups off the UI thread and outside the lock. Reuse immutable candidate data when only diagnostic text changes.

### 3. Reduce idle work and UI refreshes

- [TickAsync](../TrayApplication.cs#L273) polls completed scans every five seconds despite a ten-minute refresh interval. When no folder is enabled, a forced or overdue change can keep the expensive branch active every second. Input deferral, a hidden desktop and visible settings can also bypass the early return. Schedule the next actual scan, maintenance or rotation deadline. Keep quick polls for pending jobs and coverage changes while input is active. Wake on manual requests, settings, display and session changes. Avoid reassigning identical tray state.
- In isolated loops, activating and releasing the wallpaper service averaged 0.65 ms elapsed, topology validation 0.61 ms, and fullscreen enumeration 0.18 ms. They are small beside image work. Preserve the final fullscreen check. Cache the monitor count within [Monitors](../DesktopWallpaper.cs#L33) and reuse position reads within a synchronous step.
- [NowShowingPanel](../NowShowingPanel.cs#L47) invalidates the whole preview every second for a three-pixel progress bar. Invalidate just the strip and skip thumbnail painting when the clip misses it. [SettingsForm](../SettingsForm.cs#L390) reloads every thumbnail when one item changes. Reuse unchanged previews, suspend work when minimized, and keep the larger preview for the delete dialog. A 4K staged JPEG took about 35–41 ms of CPU to thumbnail in isolated runs. Composite previews can reopen network originals. A local crop is an option if the displayed framing is appropriate.
- [BackgroundPriority](../BackgroundPriority.cs#L5) raises the entire process to Normal while settings or the delete dialog is active. If the UI is left open, heavy workers share that priority. Profile that scenario before changing worker scheduling. Login registration, tray icon creation, monitor ordering, the folder picker, diagnostics and screenshot generation are startup or user-triggered paths with little leverage on normal swaps.

### 4. Keep the efficient paths

The [selection pool](../WallpaperPool.cs#L23) chose two images in about 1 microsecond per call with 1,414 eligible paths. A synthetic 25,000-path case with no eligible candidates forced full matching and allocated 1.6 MB per attempt. Only index eligibility by monitor size if restrictive collections frequently hit this fallback. [SQLite](../ImageCatalog.cs#L70) already skips unchanged records. Loading the active location from a catalog copy averaged 6.9 ms elapsed.

The first 64 staged sources contained 62 distinct paths. A perfect cache starting empty could have avoided at most two conversions in that sample. Defer a persistent cache until a longer reuse study justifies its disk and invalidation costs. For very small collections, suppress a repeated assignment only after verifying the actual desktop, source revision, layout, fit, background and accent obligation.

## Evidence and next verification

The unmodified Release build succeeded with zero warnings or errors. Passive process counters were sampled every 250 ms for 310 seconds. Ten staging bursts matched the catalog sizes of the corresponding PNG pairs. Each window ran from two seconds before the first large output write through one second after it, with a three-second control ending five seconds before that write. Nine pairs could be matched from preparation to the following Explorer burst. Combined figures pair those phases and subtract duration-adjusted controls. These are estimates from live activity. The first and last unmatched phases are excluded from the paired means.

A separate observer checked the displayed paths and sampled GPU counters for about 215 seconds. Six windows had complete GPU controls. Median incremental Explorer GPU engine time was about 18 ms. The app showed no measurable GPU engine time. DWM CPU was inaccessible and its raw GPU counter was anomalous, so neither is used to rank changes. Whole-system CPU deltas ranged from roughly −12 to +13 CPU seconds amid other activity, including isolated tests. No reliable whole-system saving or foreground frame-time improvement can be claimed.

Before adopting a change, alternate stock and candidate builds with the same source pairs, foreground workload, layout and accent policy. Measure from preparation through Explorer settling, with equal-length controls. Separate ordinary and due-accent swaps, timer and manual requests, local and network inputs, full and partial coverage, and successful versus discarded jobs. Record app, Explorer, DWM and system CPU, GPU engine time, peak private memory, I/O, and foreground p95 frame time. Verify both displayed sources and visual output. Include at least three ten-minute refresh cycles for idle comparisons. The short live sample here cannot establish long-term idle cost.
