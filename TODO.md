# CES TODO

CES = Compare + Spot + Analyse modes, v0.3.8 (2026-11-21).

Done: whole-title sync, PAL speed, edits, sessions, ranking, difference/flicker, detailed shots (2026-11-15);
artefacts (grain/banding/halos/chroma), audio remaster/upmix checks, HDR10+/DV metadata, subtitles (burn-in, timing),
slow.pics + BBCode/Markdown, screenshot cache / hardware decoding, grade & framing (remasters), still images (2026-11-16);
grade + frame checks saved in sessions, DVD subtitle timing, frame-exact cuts, telecine (IVTC) pairing, metrics
first-frame alignment, dropped/duplicated frames, grade over time, dirt/speck and stabilisation checks, README
screenshots from synthetic sources (2026-11-16).

Open:
- [x] Analyse mode (2026-12-01): third mode next to Spot / Compare (Ctrl+3, own source + folder tree) checking one
      release for playback glitches, whole title or around a reported time (Ces.Core/Analysis: GlitchScanner reads
      the title once, video as 64x36 frames on stdout + each audio track over its own local TCP socket;
      GlitchDetector: missing/repeated/frozen/odd/damaged frames, green blocks, black flashes, audio dropouts, gaps,
      clicks; harmless look-alikes told apart: strobe, flashes, rapid cutting, edited stills, percussion clicks in
      every track; decoder/demuxer messages merged and explained). Frame chart, change-per-second chart, filmstrip
      of every frame +-1 s with a large preview; copy / save as text. CLI `ces analyze`. Tested on a 2:22 1080p concert
      reported glitchy: strobe passages only, no damage.
- [x] Analyse tools (2026-12-01, user: "multiple tools like duped frames, bad audio, bad picture, bad video and a few
      others"; modes now ordered Compare / Spot / Analyse = Ctrl+1/2/3): tabs Overview, Duped frames, Bad picture, Bad
      video, Bad audio, Black & silence, Interlacing, Bitrate, all from the same single ffmpeg run (filter_complex split:
      64x36 frames + sampled full-size frames through idet/signalstats/cropdetect/blockdetect/blurdetect; framecrc of a
      video stream copy for packets). Ces.Core/Analysis/AnalyseData.cs, AnalyseDetectors.cs, AnalyseReportText.cs.
- [x] Faster whole-title Analyse (2026-12-01, user: "is there anyway to increase checking a whole title" → "install the gpu
      options"): measured the ffmpeg run is bound by its single filter thread + CPU decoding; whole titles >= 10 min now
      read as 2 parts at once (1 s overlap, cut + joined: FrameData/AudioWindows/PictureSamples/PacketData append),
      picture samples every 2 s; GPU (fast) / --gpu = -hwaccel (d3d11va/auto) + 3 parts. GPU decoders report no decode
      errors (tested: 108 vs 0 on a damaged stream) — said in the report and tooltip.
- [x] Analyse in the report (2026-12-02, user: "add analyse to the html report, if it is selected to analyze the item"):
      Analyse tick on each Compare source card (CompareItem.AnalyseSelected; cached whole-title result picked up on
      ticking; saved in .cesc with the result minus chart data, GlitchReport.ForReport); Compare all step "Analyse
      (playback check)" for ticked sources; Report/AnalyseSection.cs: HTML section (cards per source, tools, red/amber),
      report.txt ANALYSE part, plain-summary "Playback check (Analyse)" line; Analyse-mode checks of a compared source
      tick it and share the result; `ces report --analyse [--gpu]`.
- [ ] Analyse: calibrate on a release with real damage (bad rip, broken RAR) to confirm the damage levels
- [x] Report export as one archive (2026-11-21): File › Export writes a .zip or .tar.gz with index.html + images,
  summary.txt (the comparison in plain words: what was compared, short answer, differences, closeness in words,
  findings explained, glossary of the words used; also on top of the HTML) and report.txt (every tab as text).
  File › Open exported report / drop / command line opens it in a viewer straight from the archive (summary, details,
  screenshots, "Open in browser"). Spot export has the same archive (CSV, details, plain summary). CLI:
  `ces report --out x.zip|x.tar.gz`, `ces show-report x.zip [--full]`.
- [x] Compare all (2026-11-21): one button / Ctrl+Shift+A runs sync, screenshots, video, audio, metrics, remaster and
      subtitle timing; a dialog lists the steps with rough times (Ces.Core/Compare/CompareAllPlan.cs: scaled by duration,
      resolution, counts; per-step factors learnt from real runs in settings CompareAllFactors), steps with results
      already unticked; hourglass (sand drains with elapsed / (elapsed + left)) + "about n min left" in the job area;
      Stop halts the current step and skips the rest; summary per step. Tested on a 3-min 1080p remux vs 720p encode pair (1:41).
- [x] Release notes (2026-11-23, Report/ReportNotes.cs): the comparison as two paragraphs of reviewer-style prose
      (sources by release group; VMAF closest/lowest, master vs re-grade with contrast/tone/tint, grain ratio, size;
      audio tracks and the only lossless one, dropped/duplicated frames, subtitle match share, verdict). Notes tab,
      top of the HTML report and summary.txt, NOTES in report.txt, `<release>-notes.txt` in the archive. Archive files
      named after the reference release (`<release>-summary.txt` / `-report.txt` / `-notes.txt`), screenshots after
      their source (`<source release>-shot-01-1.png`); old archives with plain names still open. `ces show-report --notes`.
- [x] Saved results inside the report archive (2026-11-23): `<release>.cesc` (paths from the release folder down,
      SessionFile.WithReportPaths); Ctrl+L / drop / command line on the archive opens the comparison directly
      (MainWindow.ArchivedSession.cs: finds the releases next to the archive, in last/report/recent folders, next to
      sources already found, else asks for the release folder); viewer button "Open comparison". Subtitle timing
      results are now saved in comparisons too (SessionSubtitles). Not yet driven end to end in the GUI.
- [x] Report charts (2026-11-23, Report/ReportCharts.cs, inline SVG in the sources' colours): Video analysis (native
      resolution, H/V detail spectrum), Audio analysis (average spectrum), Quality metrics (one chart per metric, every
      compared release its own line; one table for all pairs), Subtitles (shift per line), Remaster (tone curve with the
      'same' diagonal, grade over time).
- [ ] slow.pics upload not tested live (publishes images) — try once with the user's OK
- [x] slow.pics uploads carry no release names (2026-11-21, Share/SceneName.cs): comparison name = the film title
      ("Old Film (1970)", also when a release name is typed), sources "1 · Blu-ray 1080p AVC" (or a label that is not a
      release name), captions scrubbed ("worst for source 2 · …"), files sent as 01-1.png, PNG text/time/Exif chunks dropped.
- [x] Dolby Vision on real files (Jellyfin test clips, profiles 5 / 8.1 / 8.4, 2026-11-18): RPU read for every profile,
      mastering-only RPU (ffprobe prints no level-1 blocks) not mistaken for per-shot metadata, tidy HDR line.
  - [x] Per-shot DV values (2026-11-18): own RPU parser (Analysis/DoviRpu.cs: mapping, NLQ, DM data, extension
        blocks L1 / L2 / L6), RPU copied (not decoded) from the keyframe, frame picked by FFmpeg's -debug_ts packet
        times; trusted only when its source max equals FFmpeg's. The Jellyfin clips do carry L1 (the "mastering only"
        verdict was ffprobe not printing it): 8.1 / 8.4 follow the picture, P5's L1 is constant. Trims (L2) listed.
        Not covered: AV1 (profile 10) RPUs, use_prev_vdr_rpu, the CM v4.0 second block set (L3/L8–L11).
- [x] Chroma-origin check under lossy re-encodes (2026-11-18): "probably upsampled" hint between -8 and -4 dB, tested
      to CRF 35 (coherence / local-energy alternatives tried: codec noise correlates with luma edges too). Real camera
      4:4:4 (Xiph SVT park_joy / old_town_cross): genuine reads -1…+7 dB (no false alarms), but upsampled real footage
      only -0…-7 dB, so many upsampled+re-encoded real files are not caught.
- [x] Sync rescue (2026-11-18): when the audio does not match (other mix, delayed-video remux) the picture alone finds
      the offset (candidates from the audio + a grid near zero, best agreed frame match; integration test).
- [x] Inverse telecine on real material (2026-11-18): Night of the Living Dead, public-domain NTSC DVD (film by
      repeated frames, 1 in 5) vs a 1080p 23.976 release: frame-repeat pulldown detected, a different and shorter cut
      mapped in 16 sections (weak but agreeing audio probes count), screenshots land on the same frames.
  - [~] Frame-exact cuts on that pair (2026-11-18): picture matching no longer needs similar transfers (another grade /
        framing / grain): neighbour shifts are left out of the clarity check, and when pixels are unclear the motion
        signature (frame-to-frame change) finds the shift and pixels pick the exact frame — 6 of the pair's sections
        now get a picture-matched offset (was 0); cuts split by summed costs instead of a fixed threshold (1 placed).
  - [x] Picture-based edit mapping (2026-11-19): Analysis/MotionSignature.cs reads each title's whole motion
        signature once (32×24 grey, streamed; CUDA decode with CPU fallback; kept in the results cache), locates
        every 10 s reference window anywhere in the other (FFT NCC on log-compressed signatures), runs of equal frame
        shifts become sections, steps placed by the signatures (gap = shift drop) then on the frame by the pixels (4 at
        a time). Edit detection tries it first, before any audio is decoded; the audio map is the fallback.
        NOTLD HD vs DVD: 62 sections, offset creeping -5.2 → -39.0 s in small splices, a few 3–8 s gaps, no more
        invented long "not in this source" parts (11 min). Age of Ultron: Blu-ray vs a 1080p encode → one offset,
        0.000 s (7 min); 2160p remux vs a 2160p encode → -0.001 s (21 min, both 4K decodes share NVDEC).
        Found on the way: Blu-ray main title picked a 6 h decoy loop playlist (now: most distinct data, then longest);
        media-server connection stalled in a long run (not reproduced in a fresh process; ffmpeg now gets
        -rw_timeout + reconnect, CES_SERVER_TRACE logs slow reads/writes). 3D vs 2D done (2026-11-19): 3D BD (MVC) vs
        the Blu-ray → 0.000 s, identical audio, frames match; a 3D 1080p encode → 0.000 s, its video really
        ends 101 frames (4.2 s, black + a faint fade) early, so "not in this source" for the tail is correct.
        Real different cuts (2026-11-19): Armour of God HK cut vs dubbed International cut (another
        scan) → 24 sections, 22 cuts frame-exact, 597 s + 2 s tail missing (NFO runtimes differ by 599 s);
        Twinkle Twinkle Lucky Stars Extended vs Remastered → 55 sections, 41 frame-exact, 726 s missing (1:47 vs
        1:35). Plain sync used to give up there ("No reliable match": other soundtrack, nothing near the audio's
        guesses); now it falls back to the whole picture map (integration test). Earlier finding: a whole-film motion-signature alignment of this pair (10 s windows, FFT NCC)
        shows the real edit — the DVD has everything; the transfers differ by ~70 small splices (offset creeping
        -4.9 → -39.1 s in steps of a few frames) plus a few longer cuts. The audio map (different restorations, ncc
        ≈ 0.1) invents "not in this source" sections there. Use signatures to build or verify the edit map.
- [x] Release cards with value (share of the best score at share of its size, VMAF per GB), timeline strip under the
      viewer, Shift+drag region zoom across sources (2026-11-18).
- [ ] Calibrate the untagged-MP3 heuristics (Xing old/new, Blade, FhG, GOGO...) against the original
      EncSpot 2.2 on the same files (reference/orig has the old installers) and against mp3guessenc output.
- [~] Real encoder samples (2026-11-18, RareWares + Doom9 builds in testmedia-ext/encoders): GOGO 3.13 (VBR by "GOGO"
      in the Xing quality field; CBR untagged → low "GOGO or old LAME"), Helix hmp3 5.2.4 (LAME-style tag "H5.24"),
      LAME 3.95.1 and 3.99.5o, fpMP3 (LAME 3.98r; writes a truncated last frame), tooLAME / TwoLAME MP2 (still
      Unknown). Then (RareWares retro): Blade 0.94.2 (fingerprint: reservoir unused, simple stereo, no scfsi), FhG
      FastEnc 1.02 (no scfsi, heavy preflag, zero ancillary; VBR via VBRI), LAME 3.80 / 3.88 (pre-3.90 tags have no
      extended fields or CRC) / 3.90 / 3.93.1 — all 25 MP3 samples identified. FhG ACM professional 3.4 (acmenc 0.4 — needs no MSVCR71; codec registered as WOW64 msacm.l3codecp; the
      front end adds an Info header, the stream fingerprint still says FhG), iTunes 12.13.12.3 (COM ConvertFile2:
      named from ID3v2.2 TEN + iTunSMPB delay/padding; untagged: no scfsi and no preflag at all), Xing 1.5 (installed into testmedia-ext; its x3enc CLI: CBR = "Xing (old)" by no short blocks, VBR by its Xing
      header, whose frame count includes the header frame itself — no longer reported), FhG MP3 Surround 1.5 (licence accepted
      with the user's OK): CBR confirmed by the same Fraunhofer fingerprint (VBR modes fail silently). Still missing:
      FhG mp3enc 3.1 (skipped for now: paid encoder that waits for a licence key; the RareWares copy is a warez rip), DOS-only l3enc / LAME 3.97d, a fingerprint for MP2
      (tooLAME / TwoLAME).
- [x] Spot: lossless-source check for FLAC and WAV (2026-11-18): lossy-source brick wall, upsampling cliff at
      22.05/24 kHz, padded bits; Source column, Spectrum tab, CSV.
- [x] Music Blu-rays in Spot (2026-11-19): Ces.Core/Music/MusicAnalyzer.cs + `ces music`. A music title = lossless
      audio (LPCM / TrueHD / DTS-HD MA / FLAC) with songs as chapters, by release name (MBluRay, PURE, Pure Audio, BDA)
      or album shape. One row per mix (rip MKV, or each music playlist of a disc / ISO / RAR set as its .mpls path);
      the stream is decoded once and every song checked: bits used, upsampling, lossy source, mono content (side
      level L−R vs L+R below −30 dB; L = R → dual mono), peak, content range; TrueHD Atmos flagged, its 7.1 bed checked.
      Hendrix set (4 discs + 8 rips): discs = rips; Electric Ladyland 2018 disc: 5.1
      track 1 upsampled from 44.1 kHz, 48 kHz bonus playlist 16-bit padded to 24. Fixed: opening a playlist inside an
      ISO (folder walk left the image). On screen (2026-11-19): one row per disc playlist and per rip in a RAR set,
      codec / "13 tracks · 96 kHz / 24-bit · 2.0" / kbps shown; fixed: MediaInfo answers "media": null for paths
      of 260+ characters (row failed with a JSON error) → \\?\ prefix, null skipped.
  - [ ] Atmos rip decodes at ~0.2x real time in the GUI (ffmpeg 1 core in kernel time, GUI idle) but ~20x in the
        CLI and from the GUI's media server directly; suspect the stdout pipe consumer (Parallel.ForEach +
        sync-over-async in SpotView.AnalyzeOne). Needs a stack dump of the GUI to confirm.
  - [ ] Source / Problems columns not looked at on screen (off to the right; the grid offers UIA no scrolling).
- [x] Compare of two mixes of one album (2026-11-19): Ces.Core/Music/MixAligner.cs. Different mixes share no
      waveform (audio sync: ncc 0.05–0.14, no match), so when both titles are music with the same song count, sync
      goes song by song: onset envelope (positive log-spectral flux 125 Hz–6.25 kHz, 100/s), 8 s windows every 5 s
      found in the other mix's song ±20 s, then piecewise lines (RANSAC over window pairs, ±30 ms) → per stretch an
      offset and its own speed (SyncSection.Speed). Axis stereo vs mono: 12 of 13 songs (EXP is another recording),
      the mono songs run 0.09–0.55 % off speed; stereo vs Atmos: 13 of 13, song 7 edited inside (−0.4 s at 16:53).
- [ ] Packaging like TaoExif: Inno installer + win zip (bundled ffmpeg full + MediaInfo, updater), .deb, linux
      tarball (done: Debian 13 + Ubuntu 24.04 .deb), macOS .app.
- [x] Results cache (path + size + mtime), 2026-11-18: Spot file results and Compare results (video/audio analysis,
      sync, remaster checks, metrics, BDInfo full scans) come back when a file is seen again; LRU size limit in Settings.
      Saved Spot results (.cess), Save details (text / JSON), Compare tab Copy / Save… as text, File › Save results
      (Ctrl+S, per mode) / Open saved results (Ctrl+L), always-visible job area + Stop at the bottom right.
- [x] Column chooser (header right-click, Spot › Columns), saved widths/order/sort (2026-11-18).
- [x] Extra formats (2026-11-18): WAV, Ogg Vorbis/Opus/FLAC (page CRCs), M4A AAC/ALAC, AC-3/E-AC-3 in MP4 incl.
      Dolby Atmos (JOC) — checked on 156 real Apple Music Atmos tracks.
- [x] BDInfo engine (UniqProject/BDInfo 0.7.6.2, LGPL 2.1) in external/BDInfo as its own BDInfo.dll (kept outside
      the single-file ces.exe, LICENSE-BDInfo.txt in the packages); reads BD folders, ISOs and ISOs inside RAR sets;
      `ces bdinfo` (2026-11-17).
  - [x] Compare: BDInfo tab, the in-depth option: quick read on add, Full scan of each compared title, quick
        summaries side by side with differences highlighted, full reports (copy / save), in the HTML report.
  - [x] Spot: video formats too (2026-11-18, via ffprobe/MediaInfo; ISOs, disc folders, video in RAR sets), at a quick glance: MKV/MP4/M2TS/BD/DVD in the list with codec, profile, resolution,
        HDR, bitrate, encoder library + settings (x264/x265 info string), audio + subtitle tracks; details window.
        BD folders/ISOs via BDInfo's quick read; MKV/MP4 need ffprobe or MediaInfo (Spot needs no ffmpeg today).
  - [ ] A built-in Blu-ray test fixture (tiny BD authored with tsMuxeR); real-disc test runs with CES_BD_SAMPLE.
- [x] Light mode and Follow system (switches live with the OS theme), 2026-11-18: Light and Dark define the same 97
      keys in Theme/Colors.axaml (Fluent overrides incl. buttons, toggles, text/combo boxes, check/radio, scrollbars,
      expander, menus, tooltips, progress); no hard-coded UI colours left in code (ThemeResources.Themed binds code-built
      controls, custom-drawn charts repaint on ActualThemeVariantChanged); title bar, message boxes and About follow the
      theme. CES_THEME=Light|Dark|System overrides the setting for one run. Dark is pixel-identical to 0.3.1 (tour diff).
      The HTML report follows the system's light/dark setting (2026-11-23; Auto / Dark / Light switch in its header,
      remembered by the browser), charts included.
- [x] Published on GitHub as Taoism/CES (v0.3.0 2026-11-16, v0.3.1 2026-11-17, v0.3.2 2026-11-18, v0.3.3 2026-11-18)
