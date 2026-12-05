# SDD ledger — plan: docs/superpowers/plans/2026-12-04-musicburner-v1.md

Spec: docs/superpowers/specs/2026-12-04-musicburner-design.md
Branch: feat/v1 (from master 664a71a)
Models: implementers = opus (user: "subagentes de tu mismo modelo"); task/final reviews = fable (user preference).

## Pre-flight scan

| Pair / task | Produces vs consumes | Finding |
|---|---|---|
| T1 → all | contracts | ok |
| T12 (Core) ↔ T9 (Audio) | BurnSettingsSnapshot uses ReplayGainMode defined in Audio | CONFLICT: Core cannot ref Audio |
| T5 ↔ T6 | CdTextEncoder.ToLeadInSectors | ok (stub until merge) |
| T7 ↔ T6 | CdTextEncoder.Decode | ok (stub until merge) |
| T4/T5/T7 ↔ T2 | fixtures tests/fixtures/gu90n | ok (synthetic until HW capture) |
| T9 ↔ T10 | ReplayGainCalculator | ok (gain 1.0 until merge) |
| T15 ↔ T6/T9/T11 | Transliterator, CdTextUsage, AudioProbe, TagReader | ok — T15 runs after streams merge or uses fakes |
| T7 / T9 package adds | System.IO.Hashing, SkippableFact | CONFLICT risk: parallel edits to Directory.Packages.props |
| Streams B & C | both add tests in Optical.Tests | ok, disjoint folders |
| T0 step 5 / T0 step 6 linux | WSL dotnet missing | user installing |
| Each task self-consistency | T1 layout example 975/2775 consistent; T5 opcode list ok; T14 79 min label ok | ok |
| Skill rule "never parallel implementers" vs user instruction | — | user override |

Rulings:
- Ruling: ReplayGainMode enum lives in Core (MusicBurner.Core.Model) defined in T1 — Core cannot reference Audio — cost if wrong: trivial move.
- Ruling: T0 pre-registers all packages (incl. System.IO.Hashing, Xunit.SkippableFact) in Directory.Packages.props and adds PackageReferences per project so streams never edit shared build files — avoids merge conflicts — cost: unused refs until used.
- Ruling: Streams A–F run in parallel in separate git worktrees (user explicitly asked for parallel), merged by controller into feat/v1 one at a time — cost: merge conflicts handled by controller.
- Ruling: T0 Linux verification (step 6 WSL) deferred until user confirms WSL dotnet install; CI job still created.

## Progress
- T0 dispatched (base 664a71a), implementer opus
- T0 implementer DONE_WITH_CONCERNS 848061c. Ruling: accept FluentAssertions 8 (test-only, not shipped; OSS use allowed) — cost: swap to Shouldly later. Ruling: DI/Hashing pinned 10.0.x LTS — consistent with net10 — cost: none. Ruling: per-project loop in test-linux.sh fine.
- T1 dispatched (base 848061c)
- T0 review dispatched (fable). T1 implementer dispatched (opus) in parallel (read-only reviewer, no conflict).
- Ruling (T1): ReplayGainMode in Core; image frame 0 = LBA -150; boundary = round(cumFrames/588) AwayFromZero, pad ceil when pause follows; Isrc never inherits — from spec §6.3/§9.2 — cost: layout tests rewrite.
Task 0: complete (commits 664a71a..848061c, review clean)
- Ruling: publish props owned by T19 — plan places publish there — cost: none.
- Ruling: switch FluentAssertions to 7.2.0 (Apache-2.0) after T1 lands, before streams — GPL repo should not carry non-commercial-only dep — cost: minor API diffs.
- Parked minors: CI push filter/cache, DataGrid 12.1.2 vs Avalonia 12.2.1 (recheck in T15).
- T1 implementer DONE 6176952. Ruling: UI clearing a cell sets Own[f]=null (T15) — keeps empty-string explicit possible — cost: none.
- c637192 controller: FA 7.2.0 pin (tests 23/23). Briefs T2–T16 extracted.
Task 1: complete (commits 848061c..6176952, review clean)
- Controller doc ruling: IPcmImage.Read semantics + TotalFrames=(LeadOutLba+150)*588 (commit next). Parked minors T1: clamp drift only for invalid layouts (Build meaningful only when Validate clean), no range guard on InitialSilence (caller/App enforces 0–10 s), Isrc "" vs null, double rounding.
- Wave 1 (parallel worktrees, base 3ea1c50): A=T2,T3 · B=T4,T5 · C=T6 · D=T10,T8,T9 · E=T11,T12 · F=T13,T14,T16. Deferred: T7 (needs T4 MmcDevice/FakeTransport + T6), T15 (needs T6,T9,T11).
- Ruling: SaoBurner ctor takes Func<CdTextBlock, byte[]> leadInEncoder (Optical can't ref Core.CdText impl? it can, but T6 lands in parallel) — wired to CdTextEncoder.ToLeadInSectors in T17 — cost: one ctor param.
- Ruling: T16 eject via injected IDriveCommands { void Eject(); } defined in App; real impl in T17.
- Ruling: D runs T10 first; T8 uses WSL mingw if present, else pinned BtbN lgpl-shared win64 build with SHA256 for dev (script kept) — spec §12 allows trusted LGPL binaries.
- Wave 1 dispatched: A(T2,T3) B(T4,T5) C(T6) E(T11,T12) F(T13,T14,T16). Stream D dispatch (T10,T8,T9 with prebuilt-binary download fallback) DENIED by auto-mode classifier; re-dispatched as T10 only. T8/T9 held: need user's WSL mingw toolchain (no third-party binary download). Ask user.
- T10 DONE_WITH_CONCERNS da933f7 (branch worktree-agent-a976cdd7eafb7ba6c). Ruling: accept -23dBFS→-23LUFS test (plan value wrong per Tech 3341); sample peak limiter ok (spec says limit by peak). Note: worktree agents can't write to main .superpowers — tell them to report into worktree path.
Task 10: complete (commits 3ea1c50..da933f7, review clean) — merged ff into feat/v1.
- Ruling (for T9): ReplayGain Album mode always measures the whole disc as one album (ignores per-file REPLAYGAIN_ALBUM_*); Track mode uses file track tags if present — spec "modo álbum: una ganancia para todo el disco" — cost: re-measure time. T9 must always scan peak (never pass 0). Parked: 44.1k off-band test, R128_* Opus tags (n/a formats).
- T2/T3 DONE_WITH_CONCERNS 60d7983,7c529bd (worktree-agent-a2e7dd0d6bb2af2ca). MaxTransfer 65536. Pending HW fixtures used-cdrw/empty (user). Note for B: >64KiB → E_INVALIDARG OpticalException, engine must chunk.
- T11/T12 DONE_WITH_CONCERNS bdb8fad,621cff7 (worktree-agent-a946345db4a6df700).
- Ruling T11: §11.2 "escribe cambios de CD-Text" includes disc-level (album title TALB, album artist TPE2, UPC) → TagWriter must accept disc values too; carátula is an Extra field in spec §6.3 → cover art write/read required. Fix loop after review.
- Ruling T12: BurnProject.InitialSilenceSectors is authoritative for the disc; snapshot copy is written for reference, ignored on load — cost: none.
- T6 DONE_WITH_CONCERNS 9c79094 (worktree-agent-aedd00ab9f3edc24c); libburn NIGHTCATS packs byte-exact; no RS in lead-in CONFIRMED; WSL dotnet now present (10.0.115). Ruling: Message disc-only, tracks get '' — spec Message is disc-level — cost: none.
- WSL toolchain present → T8 dispatched (opus, worktree, build from source). Reviews dispatched: T6, T11+T12 (fable). T2+T3 review running.
- T2/T3 review: Approved both (no Crit/Imp). Resumed A for hardening minors 1,2,4,5,7,8 (T2) + T3 minor1. Follow-up HW: ReadCd_27Sectors needs audio CD; used-cdrw/empty fixtures; unplug test for events.
- T11 review: Needs fixes (Imp: disc write-back, cover art, ID3v1-only read). T12: Needs fixes (Imp: snapshot InitialSilence, missing key→0).
- Ruling: cover art contract = TrackTags.Cover (CoverArt record) for read; Extra["Cover"]=image path for write; disc write via DiscTagField dict param (Genre disc-only) — §6.3/§11.2 — cost: App adapts in T15/T17.
Task 11/12: fix round 1/5 dispatched (resumed implementer).
Task 11: minor (deferred): multi-valued tags collapse on write; Label clear only first key; DiscDefaults untrimmed compare; ReadStyle.None perf; "/" split in IPLS.
Task 12: minor (deferred): settings range validation; Enum numeric names; non-int version message; .tmp leftover; SourceFrames not stored (re-probe on load).
Task 6: complete (commits 3ea1c50..9c79094, review clean) — merged into feat/v1.
Task 6: minor (deferred → fold into T7 dispatch): AsciiOnly charset code → write 0x00 (ruling: ASCII ⊂ ISO-8859-1, max player compat); Decode detect sequence gaps; Decode doc: strip 4-byte READ TOC header; char-position 13/14 vs 15 edge; ISRC/UPC normalisation (validate in UI T15); zero-tracks guard; nits.
Task 2/3: hardening round (minors) cd03cbc — scoped re-review dispatched.
Task 2: fix round 1/5 (7 addressed, 1 new Important — dataOut recovered BytesTransferred=0; commits 7c529bd..cd03cbc). Round 2 dispatched. Minor (deferred): ghost drive entry until refresh; ExclusiveAccessOwner null on COMException.
- T4/T5 DONE_WITH_CONCERNS 031b8c2,57f9281 (worktree-agent-afeebb3f1cfc34c8a). Ruling: accept lead-in data form 01h w/o CD-Text (MMC §6.33), added OPC 54 + MODE SENSE 5A — standard over brief — cost: none. Ruling: BurnProgress 0–1 per phase; UI weights 5/90/5. T6 already pads to multiple of 4 packs.
Task 2: fix round 2/5 c2906bc — re-review dispatched. T4+T5 review dispatched (fable). T7 waits for T4 approval.
Task 11/12: fix round 1 done 81c47cb (Linux pass) — re-review dispatched.
Task 2: complete (commits 3ea1c50..c2906bc, review clean after 2 fix rounds) — merged.
Task 3: complete (commits 60d7983..7c529bd, review clean) — merged.
- T8 DONE 8c35a31 (FFmpeg 9.0.3 from source, sig+sha verified, LGPL, 2.3 MiB, loader option b). Note: FFmpeg.AutoGen 9.x is MIT (fix in T19 notices).
Task 11: complete (commits 3ea1c50..81c47cb, review clean after 1 fix round) — merged.
Task 12: complete (commits bdb8fad..81c47cb, review clean after 1 fix round) — merged.
Task 11: minor (deferred): cover MIME from extension + filename in Description (sniff bytes, empty desc); Label clears ORGANIZATION/PUBLISHER; Upc ignored generic formats; cover bytes loaded every Read; FLAC Vorbis-embedded picture read path; ID3v1 fallback test vacuous (TagLib auto-copies).
- T8 review: Approved, 1 Important (non-reproducible PE timestamps). Ruling: add pcm_u8/s16be/s24be/f64le/alaw/mulaw (spec "pcm_*"). Task 8: fix round 1/5 dispatched.
Task 8: minor (deferred → T19): single-file native load relies on Avalonia natives → T19 keeps IncludeNativeLibrariesForSelfExtract + clean-machine check; THIRD-PARTY: FFmpeg 9.0.3 LGPL-2.1+ source URL, FFmpeg.AutoGen MIT; RID-conditional DLL copy for port.
- T13/T14/T16 DONE f98813a,7b3693c,cf24f19 (worktree-agent-aab187cbc1c9b8957); 46/46; screenshots look faithful to hifi-v3. Ruling: unused Avalonia.Fonts.Inter PackageVersion removed at merge.
- T4 review: Approved, 1 Imp (ready-wait). T5: Needs fixes (abort flush, NoAtip guard, OPC in test write, ready-wait). Ruling: CdTextCapable = 002Eh + MODE SELECT SAO probe with restore (§9.1 owner = T4 fix). Task 4/5: fix round 1/5 dispatched.
Task 4/5: minor (deferred): data block type 0 w/ CD-Text, first WRITE timeout during OPC, lead-in MSF 00:00:00 vs ATIP — confirm on spike T18; Test Write bit left in page 05 after sim.
- T13/14/16 review dispatched (fable).
- T13 Approved, T14 Approved, T16 Needs fixes (speed default propagation). Ruling: Mini CD ruler shows 20 label (proportional clearance) per spec §6.2. Task 16: fix round 1/5 dispatched (with T13/T14 minors folded).
Task 4/5: fix round 1 done 93517fb (96/96, Linux pass) — re-review dispatched.
- USER: no CD-RW available; wants the burn test to be a real burn of an album on CD-R (no spare discs).
- Ruling: T18 reworked → after T7+T9 merged: (1) Test Write simulation of the user's album on the blank CD-R (no disc consumed; blank-check after), (2) only if simulation + blank-check pass, real burn with explicit user confirmation, (3) verify. used-cdrw fixture capture dropped (synthetic tests cover it); empty-tray capture optional. TF fallback can only be explored via simulation. Cost if wrong: one CD-R.
Task 8: fix round 1 done 4a06d46 (reproducible, 2 builds identical) — re-review dispatched.
Task 4/5: fix round 1/5 (5 addressed, 2 new Important — probe during burn, 15-min abort flush; commits 57f9281..93517fb). Round 2 dispatched.
- Ruling: READ ATIP unconditional (OverCapacity guard), failure tolerated w/o CD-Text. Ruling: T17 DriveMonitor suspends polling during burn/erase (+ probe cached per medium).
Task 4/5: minor (deferred): ReadyWaiter no START UNIT for 02/04/02; Query blocks ~20 s (call off UI thread — T16 fix in progress); PREVENT 0 failure after complete burn reported as DriveError (T17 should treat as warning).
Task 8: complete (commits 83f18c6..4a06d46, review clean after 1 fix round) — merged.
Task 8: minor (deferred): BUILDINFO cp before import check; bad cached .asc not deleted; RootPath/Initialize outside catch; no tests for loader bad-entry/arch message; toolchain not enforced.
- T9 dispatched (opus, worktree, base eb98f9c). WSL lacks ffmpeg/lame for fixtures → asked user to install.
Task 16: fix round 1 done eae5b5f (55/55) — re-review dispatched. Note T17: must call LcdViewModel.EndOperation.
Task 4/5: fix round 2 done d96c088 (103/103, Linux pass) — re-review dispatched.
Task 13: complete (3ea1c50..f98813a, review clean) — merged. Task 14: complete (f98813a..7b3693c + eae5b5f, clean) — merged. Task 16: complete (7b3693c..eae5b5f, clean after 1 fix round) — merged.
Task 14/16: minor (deferred): stale Media/CanRecord during async query (T17 revalidates at REC); fire-and-forget refresh exceptions unobserved; test thread-safety flake risk; 74-min "70" label may touch "74 min" at MinWidth (check visually in T15); theory name stale.
Task 4: complete (3ea1c50..031b8c2 + fixes ..d96c088, clean after 2 rounds) — merged. Task 5: complete (031b8c2..d96c088, clean after 2 rounds) — merged.
Task 4/5: minor (deferred): probe caches transient false; cache key lacks drive identity (one provider per drive — T17 must honour); OpticalException w/o sense skips probe restore. AVLN5001 Watermark obsolete warnings (fold into T15).
- Wave 2 dispatched (base 90b2b46): T7 (+T6 minors: decode gap, charset 0x00 ruling) and T15 (IAudioProbe in App adapter ruling; ISRC/UPC validation; Watermark fix; 74-min ruler check). T9 running.
- T9 DONE fd6ca16 (63/63, fixtures committed; user installed ffmpeg/lame). Review dispatched.
- T7 DONE a781509,2d273af (Windows+Linux pass). Review dispatched.
Task 7: review Needs fixes (offset-search transfer bound, CD-Text not-verifiable mapping, offset re-anchor). Fix round 1/5 dispatched (minors folded).
- T9 review: Approved (no Crit/Imp). Hardening round requested (swr FLTP internal, per-track length check, wrap errors, null checks, DamagedFrames, DriveInfo volume) before merge.
Task 9: minor (deferred): same dither seed per group (inaudible); RG track-tag path untested; >2ch downmix untested; determinism per machine (SIMD); triple open cost.
Task 7: fix round 1 done 624de6f — re-review dispatched.
Task 9: hardening round 3d2e655 (70/70) — re-review dispatched. T17 must handle UnsupportedAudioReason.Changed.
- T15 DONE_WITH_CONCERNS 74540c4 (82/82). Plan gap found: §11.3 Nuevo/Abrir/Guardar/Guardar como UI not in any brief → Ruling: assign to T17 (integration) — cost: T17 larger.
Task 7: complete (90b2b46..624de6f, clean after 1 fix round) — merged.
Task 7: minor (deferred → T17 UI): show CD-Text NotVerifiable distinctly in LCD/report (VERIFY OK + "CD-TEXT N/V"); C2 disabled on any key-5; single-track re-anchor fallback.
Task 9: hardening re-review 5/6 addressed; item 6 reverted by ruling (drive enum stall risk) + exact length non-resampled — round sent.
- T15 review: Needs fixes (UPC-A 12→MCN crash, invalid codes reach burn, header ignores lock). Rulings: UPC-A→"0"+UPC; invalid ISRC/UPC dropped from burn (warn, don't block); header shows all CD-Text disc fields always (§6.1.2), UPC in Extra; typing starts edit; Duración/Origen before Extra cols. Task 15: fix round 1/5 dispatched.
Task 15: minor (deferred): single-row drag only, no insertion indicator; second-import inherit-equal behaviour untested; fill-down from inheriting row stays linked.
Task 9: complete (eb98f9c..6a1f120, clean after 2 hardening rounds) — merged.
Task 9: minor (deferred): 44.1k float test should assert gain≠0 and no .mbimg leftover; \?\ paths skip free-space check.
Task 9 merged c23f64e. T18 tool dispatch (build only; HW runs by controller with user).
- T18 tool DONE 59942df (plan-only smoke OK, no writes). Safety review dispatched before HW use.
Task 15: fix round 1 done c1357cb (App 96, Core 98) — re-review dispatched.
- USER: Fable reviews only for complete deliveries, not per task. Ruling: per-task reviews/re-reviews now use model sonnet; Fable only for final whole-branch review (and milestone deliveries).
- T18 tool safety review: SAFE TO USE; hardening round sent (QuickEdit, double Ctrl+C, enforce TestWrite bit in simulate, hashes, drive required, keep-awake).
- T15 re-review: 3/3 addressed; new Important (OneDrive reparse-point folders skipped) + HasInvalidCodes hint → round 2 sent.
- T18 tool hardening 3cddcc6 done; T15 round 2 b2e3fd4 done — sonnet re-reviews.
Task 15: complete (90b2b46..b2e3fd4, clean after 2 fix rounds) — merged.
Task 15: parked — Space starts an edit with " " — Ruling: matches Excel spreadsheet behaviour (spec "tipo hoja de cálculo"); earlier finding was Minor — cost: trivial revert.
Task 15: minor (deferred): RedBookCodes in DiscLayoutBuilder.cs (move to own file); no binding test for HasInvalidCodes hint.
- T17 dispatched (opus, worktree, base 7234c35) with rulings incl. .mbproj UI plan gap.
- BurnSpike hardening SAFE TO USE (sonnet) — merged. Watch log for 'RECOVERED MODE SELECT(10)' before cue sheet on simulate.
- T18 SIMULATE RESULT: drive GU90N accepted MODE SELECT TW=1 but WROTE FOR REAL (disc now closed, TOC 8 tracks matching layout). TestWriteNotHonored caught post-burn. Running read-only --verify.
- Verify run hung at Verifying 0% 11+ min (killed). READ CD HW test passes on burned disc. Debug agent dispatched (systematic-debugging, --trace). T17 told to keep off the drive.
- Ruling: simulation must be treated as untrustworthy on GU90N: TestWriteNotHonored → app hides simulation for that drive (already T17 rule) + spec note.
- T17 DONE_WITH_CONCERNS 6d1226b,78233f0 (App 171/171). Real smoke pending (drive reserved). Review (sonnet) dispatched.
- T17 review (sonnet): Needs fixes (startup freeze, REC vs Open/SaveTags race, TestWriteNotHonored message, verify exceptions). Rulings: persist per-drive sim-not-honored flag; auto-verify after TestWriteNotHonored; first-simulation warning prompt; CD-RW erase is real even in sim. Task 17: fix round 1/5 dispatched.
Task 17: fix round 1 done e2b132f (App 190/190). Ruling: drive confirmed to honor simulation is remembered (no re-warn) — accepted. Re-review dispatched.
Task 17: fix round 1/5 (4 addressed, 1 new Medium — NotHonored lost on cancelled auto-verify; commits 78233f0..e2b132f). Round 2 dispatched.
Task 17: complete (7234c35..071cf8f, clean after 2 fix rounds) — merged e5b16c7. Pending: real-mode smoke (t17-real.png) + 7 HW Platform tests once F: free.
Task 17: minor (deferred): prompt stays visible after cancel; estimate uses max write speed as read speed.
- Verifier stall fixed (c55e678, 22ce1c2 on feat/v1, 159 Optical pass): max 3 anchors, progress per READ CD, sense-less failure → chunk unreadable, 3-min stall guard. Needs sonnet re-review.
- REAL DISC RESULT: TOC OK (8 tracks, closed), CD-Text absent in lead-in, every audio sector unreadable (constant sample + full C2), incl. LBA 0–224 silence. Hypothesis: GU90N under Test Write wrote TOC/closed session but did NOT write program area (nor our R-W lead-in). Alt: bad write at 16x. Not yet confirmed in another drive/player. Asked user.
- USER: will get ONE last test CD-R; must solve the problem for real. Ruling: no more simulation on GU90N; next is a real burn 8x with --trace after a deep audit of the SAO write path vs cdrdao/cdrecord/libburn (opus, read-only). User must close WMP/autoplay before burning.
- Verifier fix 22ce1c2 review (sonnet): Approved; follow-ups (heartbeat 0–2%, abort on consecutive no-sense failures, stall clock reset) sent to debug agent.
- Verifier follow-ups a19c49b (Optical 164, Linux pass) — sonnet re-review.
- Verifier a19c49b re-review: all ADDRESSED, no false-OK path. Deferred low: candidate iterator one step ahead (wasted decode).
- SAO audit (opus): no definite bug; sequence matches cdrdao/libburn/cdrecord. Hypotheses A (TW honoured, phantom closed state) vs C (TW ignored + bad physical burn). Decisive zero-risk check: visual band on the coaster. Hardening dispatched: page05 bytes 7/14-15/16-47, read-back page 05h before cue sheet, log write speed. Recommended real burn: 10x, BUFE, --trace, good USB power.
- New disc in tray: plan-only → CdR Blank, 79:57:70.
- Hardening 28bdb56 (Optical 182, Linux pass): page05 bytes 7/14-15/16-47, read-back check before cue sheet, speed log. Needs sonnet re-review.
- BLOCKER now: AcquireExclusiveAccess fails E_FAIL 0x80004005 (owner empty) on the new blank disc; build servers killed, still fails. Suspect Explorer/shell holding F: (staged desktop.ini burn area / open window). Asked user to close Explorer on F: and clear staged files.
- Exclusive: non-force E_FAIL, force works (PowerShell). Force-fallback fix dispatched.
- Exclusive force fallback 7957a3d: HW exclusive tests 9/9 pass.
- 28bdb56 review (sonnet): SAFE for real burn. Ruling: NO re-simulation on the last disc (drive might lie about TW). Real burn 10x --trace --verify, run by user (interactive YES). Metadata copied to .superpowers/ceiba-bruja-2026.json.
- User: both discs are black CD-R (no visual check possible). Building read-only QProbe to test Q subchannel on the old disc (decide A vs C). Black dye media → higher risk of C.
- QProbe on OLD (simulated) disc after reinsert: discStatus=EMPTY, track1 Blank=True, freeBlocks 359843, TOC 05/24/00 (none), Q reads 05/21/00 everywhere → disc is BLANK. Hypothesis A CONFIRMED: drive honoured Test Write; closed state + TOC + garbage reads were phantom drive state until reload. Old disc still usable. Our write sequence not at fault. Real burn GO.
- Ruling: after any simulation/burn, force media reload (eject/reinsert prompt) before trusting state; TestWriteNotHonored detection gave a false positive on GU90N → App must not mark drive as not-honouring without a post-reload check.
- REAL BURN (log burnspike-20261204-175736): write speed page2A 10x; lead-in 34 s, program 3:09, finalize 9 s; "real burn completed without drive errors". Verify: READ TOC fmt5 sense-less timeout 10 s, then disc ejected (02/3A) → verifier looped ~13k failing READ CDs (02/3A, 02/04/01) then aborted on 06/28. BUG: verifier must abort immediately on 02/3A and handle 02/04/xx via ready-wait, 06/28 → restart. User says drive didn't accept disc back.
- After reinsert: QProbe on burned disc → closed, TOC 8 tracks exact LBAs, track1 Blank=False, Q at LBA0 valid CRC + MSF. Disc physically written. Read-only --verify running.
- *** VERIFY OK on real burned disc (log burnspike-20261204-180517): TOC OK, CD-Text Ok, offset -132, all 8 tracks 0 differing / 0 C2, 276 s. First real SAO+CD-Text burn SUCCESS. ***
- Next: (a) fix verifier no-medium handling (02/3A abort, 02/04 wait, 06/28 refresh) + TestWrite phantom state (require reload before judging; no false TestWriteNotHonored) + post-burn auto-eject → prompt reinsert; (b) T19 publish; (c) real-mode app smoke; (d) final Fable review.
- Dispatched: HW-findings fix (phantom TW state, no-medium verify, post-burn reload) and T19 publish, both in worktrees from d3305f5.
- User: Explorer opening F: ejects the burned disc ('Inserta un disco'). MediaLoaded=False now. Burn staging folder has only its hidden/system desktop.ini (shown as pending by Explorer). Disc verified bit-exact by READ CD. Waiting car test / WMP legacy test.
- T19 DONE 955666e: MusicBurner.exe 49.3 MB (compressed single-file), FFmpeg loads from extraction dir, clean-env demo OK. Spec §10 fix: FFmpeg.AutoGen is MIT. Pending review.
- T19 review: approved with fixes (TagLib# embedded wording + rebuild path, GPL source offer, minors). Ruling: source URL placeholder <REPO_URL> until user decides hosting. Clean-machine UI import + read-only folder fallback → T20. Spec §5/§10 FFmpeg.AutoGen → MIT (controller fixes spec at end).
- HW-findings fix a575d0c,4337561 (Optical 197, App 199, Linux pass). Sonnet review dispatched.
- HW-fix review (sonnet): approve; Important: require observed unload after eject before judging simulation; + disc identity check, BurnSpike inconclusive mapping, 06/28 first-TOC retry. Round 1 sent.
Task 19: complete (d3305f5..1612751, clean after 1 fix round) — merged. TODO before distribution: <REPO_URL>; clean-machine UI import + APPDATA fallback in T20.
- HW-findings fix complete (d3305f5..1154e80, clean after 1 round) — merged. Deferred minors: identity check w/o ATIP may say OtherDisc for a real burn; unload wait caps polls not wall time; BurnSpike EOF on ReadLine; identical-ATIP blanks indistinguishable.
- REAL-MODE SMOKE FAILED: published app shows SIN GRABADORA after 60 s (drive present; console tools see it). Debug agent dispatched (read-only HW).
- Burned disc: Windows MediaLoaded=True but VolumeName/Size empty (no 'Audio CD' mount); WMP doesn't list it; Explorer open → eject. Phantom disc (no CD-Text) did mount. Hypothesis: READ TOC fmt5 stall on this drive/disc. Forwarded to debug agent.
- Real-mode bug root cause: DriveMonitor.Publish replaced equal snapshots → VM stale-guard dropped events forever. Fixed 8a08f64 (+opt-in --diag log). App 205 ×25 runs. LCD now shows F: GU90N.
- READ TOC fmt5 on the burned disc: 12.3 s first, ~8.07 s every time (others 0–6 ms); CD-Text intact (18 packs CRC ok). Likely cause of Windows not mounting/ejecting. Unknown: drive behaviour vs our lead-in → compare with a pressed CD-Text disc.
- Open: closed CD-R reports profile 0x0008 → MediaKind.Other → LCD "MEDIO DESCONOCIDO/NO UTILIZABLE". Ruling: show closed audio disc as "DISCO CERRADO" with its TOC time (final fix wave).
- 8a08f64 review (sonnet): APPROVE. Deferred minors → final wave: sequence number instead of reference identity; diag log rotation/cap + path-privacy note; StreamWriter share mode.
- User has no commercial CD-Text disc. FINAL whole-branch review dispatched (fable) 664a71a..8a08f64, incl. analysis of slow fmt5 / Windows mount.
- FINAL REVIEW (fable): With fixes. Important: (1) used CD-RW never erasable/burnable from UI; (2) Save tags overwrites/deletes album tags on every file; (3) App REC path never real-burned (needs CD-RW, user); (4) closed CD-R (profile 0x0008) shown unknown/unusable + simulation Unchecked instead of NotHonored; (5) <REPO_URL> before distribution. CD-Text slowness: likely GU90N firmware; no encoder change; disc-free diagnostics proposed.
- Final fix wave dispatched (one opus agent): 1, 2, 4 + minors (WriteParametersNotHonored string, capacity check before erase, light polling, visible errors, verify-error dialog, import tag order, diag rotation). 3 and 5 → user.
- Final fix wave done (fix/final-review 4c49cc3..7dd2ce6; all tests pass Win+Linux). Scoped re-review dispatched (sonnet).
- Final fix wave re-review: all ADDRESSED, no Crit/Imp. Merged.
- Final: parked — closed disc after simulation judged Written even if different pressed CD — Ruling: rare; flag only affects hiding simulation on that drive — cost: user loses simulation option on that drive until settings reset.
- Final: parked — CD-RW erased then user declines "burn without CD-Text" → erased + Cancelled — Ruling: probe only possible on blank media; acceptable, add text later — cost: one erase cycle.
- Final: parked — copies ≥2 silently skip unusable RW; tag save missing-file count; DriveStatus 'not writable' for used RW; stale LCD on swap without media event; snapshot refresh not marking project dirty — Ruling: cosmetic/low impact, defer to v1.1.
- Final fix wave merged e567e6d (App 238, Optical 204, Core 101, Audio 71, Tags 73). All tasks complete.
