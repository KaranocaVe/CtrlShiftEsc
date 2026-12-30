# Changelog

All notable changes to **CtrlShiftEsc** are documented in this file.

The format follows [Keep a Changelog](https://keepachangelog.com/en/1.1.0/), and this project adheres to [Semantic Versioning](https://semver.org/spec/v2.0.0.html).

## [0.16.0](https://github.com/KaranocaVe/CtrlShiftEsc/compare/v0.15.1...v0.16.0) (2026-12-30)


### Features

* **ci:** add automated 6-platform release package verification and rollback ([433e7c7](https://github.com/KaranocaVe/CtrlShiftEsc/commit/433e7c785a1868ac68ead1f1f5945f3e8c50d0a6))
* **core:** implement cross-platform Rust telemetry core, OS providers, and cse-cli ([bdddbc8](https://github.com/KaranocaVe/CtrlShiftEsc/commit/bdddbc806ccfa413b6b858de6125798e48f81adc)), refs [#3](https://github.com/KaranocaVe/CtrlShiftEsc/issues/3)
* **ffi:** implement flat arena C ABI, csbindgen, .NET 10 Managed SDK, and UI foundation ([db7c1bf](https://github.com/KaranocaVe/CtrlShiftEsc/commit/db7c1bf2126eb2eded794ec127bbce4a93aa424f)), refs [#4](https://github.com/KaranocaVe/CtrlShiftEsc/issues/4)
* **gpu:** replicate Windows 11 Task Manager GPU page and fix missing Windows stats ([673ef1e](https://github.com/KaranocaVe/CtrlShiftEsc/commit/673ef1eb87684bb4e4cb05d60d23010a822f5a09)), refs [#35](https://github.com/KaranocaVe/CtrlShiftEsc/issues/35)
* **i18n:** add 6 languages (zh-TW, ja-JP, ko-KR, de-DE, fr-FR, es-ES) with compiled XAML dictionaries ([b91eb29](https://github.com/KaranocaVe/CtrlShiftEsc/commit/b91eb29504a7ac1326561b81669199ea3b3545f4))
* **macos:** craft Liquid Glass app icon with Apple Icon Composer ([5010f81](https://github.com/KaranocaVe/CtrlShiftEsc/commit/5010f818903d5dc5108777e284c674e12a0594d0))
* **ui,win:** pixel-exact Windows 11 25H2 fidelity overhaul and native telemetry fixes ([237d1f9](https://github.com/KaranocaVe/CtrlShiftEsc/commit/237d1f96083658cae9c1e08756e280f9a3bf19dc))
* **ui:** 200%-zoom component-level Win11 25H2 parity & release v0.5.0 ([6eeac69](https://github.com/KaranocaVe/CtrlShiftEsc/commit/6eeac69581a49a4fe8b8061e83657a946a88464d))
* **ui:** achieve 1:1 Win11 25H2 pixel-diff parity & release v0.4.0 ([ce02f42](https://github.com/KaranocaVe/CtrlShiftEsc/commit/ce02f420c8b199a42e14910e7b93c1e1d4b1ef50))
* **ui:** bundle Brotli-compressed OFL fonts for all 8 languages ([e63d054](https://github.com/KaranocaVe/CtrlShiftEsc/commit/e63d0547b3d45bcc768b19cb831406d58012afe5))
* **ui:** implement full 8-page Avalonia 12.2 Fluent 2 GUI and desktop host ([72667b2](https://github.com/KaranocaVe/CtrlShiftEsc/commit/72667b2fd5f6bd5b5e95e281bf3345b5b91240d7)), refs [#5](https://github.com/KaranocaVe/CtrlShiftEsc/issues/5) [#6](https://github.com/KaranocaVe/CtrlShiftEsc/issues/6)
* **ui:** v0.3.0 ultra-high-fidelity WinUI 3 controls, Selawik font, Win11 macOS chrome, and fill-height charts ([9ff0ba9](https://github.com/KaranocaVe/CtrlShiftEsc/commit/9ff0ba9abf104c4a69995766e0c897975e54fcc3))
* v0.10.0 native Win11 runtime icons, cross-platform alignment, GUI/Rust perf, WinUI 3 motion & modular refactor ([304ab41](https://github.com/KaranocaVe/CtrlShiftEsc/commit/304ab418b159f74f2d9daae8b4fd7f7d1b449cd7))


### Bug Fixes

* **app-history:** fix broken App History tracking, clear, open-app, and network telemetry across all platforms ([fd4df79](https://github.com/KaranocaVe/CtrlShiftEsc/commit/fd4df79d74c8e8a3091e989f649112a387f5a621))
* **ci:** add Win32 asInvoker/PerMonitorV2 app.manifest and handle macOS VM GPU capability honestly ([b4305fe](https://github.com/KaranocaVe/CtrlShiftEsc/commit/b4305feb85a66e334102c901a0c14cf15df2755a))
* **ci:** retry macOS hdiutil create and attach on transient Resource busy ([56dca60](https://github.com/KaranocaVe/CtrlShiftEsc/commit/56dca60910fca482fa9a2b1c6cb20a98d130e716))
* **fonts:** prioritize native Windows system fonts with bundled fallback ([2ad38b6](https://github.com/KaranocaVe/CtrlShiftEsc/commit/2ad38b632dbab01ea5e77245fe40aa8f1ae11342))
* **i18n:** default to English when minimal POSIX C.UTF-8 host reports empty languages ([444b6a1](https://github.com/KaranocaVe/CtrlShiftEsc/commit/444b6a153b6a57c075cd422e576498059c56a958))
* **just:** add [extension('.ps1')] to Windows pwsh shebang recipes ([c0dab2b](https://github.com/KaranocaVe/CtrlShiftEsc/commit/c0dab2b31745abb03c45bb11af81d25edd8bd372))
* **linux:** collapse let-chain in set_desktop_entry_enabled for Rust 2024 clippy ([398b791](https://github.com/KaranocaVe/CtrlShiftEsc/commit/398b791af55a62f38f9304e9f93c22e8874a5d3f))
* **linux:** deduplicate bind-mount disk space, fix ARM64 freq/model/virt, and refine Docker harness ([61b6546](https://github.com/KaranocaVe/CtrlShiftEsc/commit/61b6546ff2dda21ee8f65b49c48772753f773b67))
* **linux:** import test helpers in linux::tests module ([334d10c](https://github.com/KaranocaVe/CtrlShiftEsc/commit/334d10cb3a0f4788c19740b4381a8e21abae3340))
* **macos:** fix 4x undercount in fast BSD process count via proc_listallpids ([80ec138](https://github.com/KaranocaVe/CtrlShiftEsc/commit/80ec138780c4f69c40c8e5dc1d4c442d837965dc))
* **macos:** gate os_version cache field behind aarch64 for x86_64 clippy ([7b86938](https://github.com/KaranocaVe/CtrlShiftEsc/commit/7b869381f7fb6df471f0d073f1c2674f828ff910))
* **packaging:** pass --timestamp=none for ad-hoc macOS codesign to avoid runner clock drift ([e42675a](https://github.com/KaranocaVe/CtrlShiftEsc/commit/e42675afa97414005d05ee983b8652e1665445bf))
* **packaging:** resolve Linux deb ICU crash, Windows zip layout, and macOS dylib install_name ([a8da791](https://github.com/KaranocaVe/CtrlShiftEsc/commit/a8da7910da6e5314f487e68dcc376d1e2ea5c28d))
* **packaging:** strip upstream dylib CMS signatures before macOS ad-hoc codesign ([4c035c9](https://github.com/KaranocaVe/CtrlShiftEsc/commit/4c035c95ea655167d81cba7d18b15de1fb6e16d3))
* **release:** stop update-tap from overwriting homebrew-tap README ([bcb2cb3](https://github.com/KaranocaVe/CtrlShiftEsc/commit/bcb2cb32d6aa32889470a5c73f91164550cea932))
* resolve interactive UI, window chrome, table, dialog, and OS backend bugs (v0.8.0) ([e50d365](https://github.com/KaranocaVe/CtrlShiftEsc/commit/e50d365f82760248892e9ef3935bf2a3384fc5be))
* **security:** upgrade Microsoft.Data.Sqlite/SQLitePCLRaw against GHSA-2m69-gcr7-jv3q and fix CI cargo-deny ([36153eb](https://github.com/KaranocaVe/CtrlShiftEsc/commit/36153eb66ec2c3582bc196a494fa1b2dcdfce395))
* **telemetry:** keep live thread and process counts available without process enumeration ([668c25f](https://github.com/KaranocaVe/CtrlShiftEsc/commit/668c25fbf4f8556055fd9a781381456947c16861))
* **ui:** achieve multi-round Win11 25H2 pixel-level and interactive parity ([df1c75d](https://github.com/KaranocaVe/CtrlShiftEsc/commit/df1c75da54090bcdf9489da8f26493864df62bde))
* **ui:** achieve pixel-level Win11 25H2 parity across all pages, menus, and dialogs ([d8f9359](https://github.com/KaranocaVe/CtrlShiftEsc/commit/d8f9359e396f9a6b26f456b7854335f6b1ea29c9))
* **ui:** align pixel-level Win11 25H2 parity across all 6 micro-audit domains ([915710d](https://github.com/KaranocaVe/CtrlShiftEsc/commit/915710d9d2d7a2b016e8c532e5912911e6ff8a25))
* **ui:** dynamically omit trailing cell divider on rightmost visible Details column ([4ced5fa](https://github.com/KaranocaVe/CtrlShiftEsc/commit/4ced5fa457d047e0378926ac109deaac8a4b0213))
* **ui:** fix clipped tree chevrons, align Win11 tree geometry, and eliminate scroll drift on expand ([626e188](https://github.com/KaranocaVe/CtrlShiftEsc/commit/626e18803fd1d54cf2a42bed8f551034e7b3b675))
* **ui:** fix dynamic hover tooltip placement and interactive UI bugs ([33cf947](https://github.com/KaranocaVe/CtrlShiftEsc/commit/33cf9476c85b91fb949dc22ac65892cc2df53246))
* **ui:** fix system language detection, closed chart leading edges, and interaction jitter (v0.12.1) ([d94aa71](https://github.com/KaranocaVe/CtrlShiftEsc/commit/d94aa717a267a1facc9b05c38aa8c570b5093aec))
* **ui:** keep headless icon test theme-distinct on Windows ([79a8206](https://github.com/KaranocaVe/CtrlShiftEsc/commit/79a8206f86ba467aedbab00faf798bbd9414707c))
* **ui:** load bundled font packs via EmbeddedResource without negative caching ([a0165ee](https://github.com/KaranocaVe/CtrlShiftEsc/commit/a0165ee735b922539545f5c6d332d5af8223250e))
* **ui:** pixel-align Win11 25H2 scrollbars, focus states, empty filter, dialogs, and macOS tiers ([0f82b41](https://github.com/KaranocaVe/CtrlShiftEsc/commit/0f82b415dbbe792af701c099de90911ef202539a))
* **ui:** prefer authentic Windows 11 per-language UI fonts across all OSes ([c5de24f](https://github.com/KaranocaVe/CtrlShiftEsc/commit/c5de24f45e7a7f2267a24caa6c806df431b459c1))
* **ui:** promote locale-matched CJK/Latin font stacks on macOS and Linux ([a7b4e23](https://github.com/KaranocaVe/CtrlShiftEsc/commit/a7b4e2347dd2b7c085c968a4d24ca60bad2f45c3))
* **ui:** remove non-Win11 notification banner, paused pill, and brand giveaways ([f54d427](https://github.com/KaranocaVe/CtrlShiftEsc/commit/f54d427edeb7499797c8c873034a858865ae59fd))
* **ui:** render pre-rasterized stock icons at 96 DPI to prevent quadrant cropping ([7c86fa4](https://github.com/KaranocaVe/CtrlShiftEsc/commit/7c86fa4f9d6d3c635fa84316a40d4efe7dbc31b3))
* **ui:** suppress unwanted Avalonia Fluent2Theme transitions and non-Win11 animations ([f0c600d](https://github.com/KaranocaVe/CtrlShiftEsc/commit/f0c600d45aae10cc205866480db31b56bdd5b888))
* **ui:** tile-by-tile Win11 fidelity & Avalonia 12 template micro-audit ([7f89f6e](https://github.com/KaranocaVe/CtrlShiftEsc/commit/7f89f6ef71869f13db9d9c91831e1aa1ecc331ee))
* **windows:** guard culture font resource updates on UI thread and scope host probes to live snapshots ([0e8bf84](https://github.com/KaranocaVe/CtrlShiftEsc/commit/0e8bf84ab68bcca25e85f137f462573c5f57dacc))
* **windows:** guard XAML fields against null during Win32 InitializeComponent callbacks ([ed48369](https://github.com/KaranocaVe/CtrlShiftEsc/commit/ed48369d91345a21aaabb3e297574d944af015e4))
* **windows:** use bool::then_some in WDDM adapter perf query for rustc 1.101 clippy ([232eeac](https://github.com/KaranocaVe/CtrlShiftEsc/commit/232eeac7b2f85a5843059e52d2ac9fdcab6fddbe))
* **windows:** WTS SID process users, strict Appx exe matching, SCM user-template filter, Regular page titles ([3fd8f35](https://github.com/KaranocaVe/CtrlShiftEsc/commit/3fd8f351ef8264ee5301528e88fa395442c61220))


### Performance Improvements

* **release:** enable R2R + partial trim, Windows single-file exe, DMG-only macOS, and Homebrew Tap sync ([a7a295a](https://github.com/KaranocaVe/CtrlShiftEsc/commit/a7a295af1bef025dde41be1ff4461b73db510c43))
* **ui:** eliminate interactive motion jank with in-place virtualization ([01ac5d9](https://github.com/KaranocaVe/CtrlShiftEsc/commit/01ac5d9aa8138f64a0e541a244bd446bd47c1f1d))
* **ui:** optimize GUI hot paths and complete Avalonia 12 desktop integration ([0532bd3](https://github.com/KaranocaVe/CtrlShiftEsc/commit/0532bd3873a8171c8544e3e3ecebc412d992b0ae))

## [0.15.1](https://github.com/KaranocaVe/CtrlShiftEsc/compare/v0.15.0...v0.15.1) (2026-12-30)


### Bug Fixes

* **app-history:** fix broken App History tracking, clear, open-app, and network telemetry across all platforms ([fd4df79](https://github.com/KaranocaVe/CtrlShiftEsc/commit/fd4df79d74c8e8a3091e989f649112a387f5a621))

## [0.15.0](https://github.com/KaranocaVe/CtrlShiftEsc/compare/v0.14.5...v0.15.0) (2026-12-30)


### Features

* **gpu:** replicate Windows 11 Task Manager GPU page and fix missing Windows stats ([673ef1e](https://github.com/KaranocaVe/CtrlShiftEsc/commit/673ef1eb87684bb4e4cb05d60d23010a822f5a09)), refs [#35](https://github.com/KaranocaVe/CtrlShiftEsc/issues/35)


### Bug Fixes

* **windows:** use bool::then_some in WDDM adapter perf query for rustc 1.101 clippy ([232eeac](https://github.com/KaranocaVe/CtrlShiftEsc/commit/232eeac7b2f85a5843059e52d2ac9fdcab6fddbe))

## [0.14.5](https://github.com/KaranocaVe/CtrlShiftEsc/compare/v0.14.4...v0.14.5) (2026-12-30)


### Bug Fixes

* **macos:** fix 4x undercount in fast BSD process count via proc_listallpids ([80ec138](https://github.com/KaranocaVe/CtrlShiftEsc/commit/80ec138780c4f69c40c8e5dc1d4c442d837965dc))

## [0.14.4](https://github.com/KaranocaVe/CtrlShiftEsc/compare/v0.14.3...v0.14.4) (2026-12-30)


### Bug Fixes

* **linux:** import test helpers in linux::tests module ([334d10c](https://github.com/KaranocaVe/CtrlShiftEsc/commit/334d10cb3a0f4788c19740b4381a8e21abae3340))
* **telemetry:** keep live thread and process counts available without process enumeration ([668c25f](https://github.com/KaranocaVe/CtrlShiftEsc/commit/668c25fbf4f8556055fd9a781381456947c16861))

## [0.14.3](https://github.com/KaranocaVe/CtrlShiftEsc/compare/v0.14.2...v0.14.3) (2026-12-30)


### Bug Fixes

* **fonts:** prioritize native Windows system fonts with bundled fallback ([2ad38b6](https://github.com/KaranocaVe/CtrlShiftEsc/commit/2ad38b632dbab01ea5e77245fe40aa8f1ae11342))

## [0.14.2](https://github.com/KaranocaVe/CtrlShiftEsc/compare/v0.14.1...v0.14.2) (2026-12-30)


### Bug Fixes

* **release:** stop update-tap from overwriting homebrew-tap README ([bcb2cb3](https://github.com/KaranocaVe/CtrlShiftEsc/commit/bcb2cb32d6aa32889470a5c73f91164550cea932))
* **ui:** remove non-Win11 notification banner, paused pill, and brand giveaways ([f54d427](https://github.com/KaranocaVe/CtrlShiftEsc/commit/f54d427edeb7499797c8c873034a858865ae59fd))

## [0.14.1](https://github.com/KaranocaVe/CtrlShiftEsc/compare/v0.14.0...v0.14.1) (2026-12-30)


### Bug Fixes

* **ui:** fix dynamic hover tooltip placement and interactive UI bugs ([33cf947](https://github.com/KaranocaVe/CtrlShiftEsc/commit/33cf9476c85b91fb949dc22ac65892cc2df53246))
* **ui:** load bundled font packs via EmbeddedResource without negative caching ([a0165ee](https://github.com/KaranocaVe/CtrlShiftEsc/commit/a0165ee735b922539545f5c6d332d5af8223250e))

## [0.14.0](https://github.com/KaranocaVe/CtrlShiftEsc/compare/v0.13.6...v0.14.0) (2026-12-30)


### Features

* **ui:** bundle Brotli-compressed OFL fonts for all 8 languages ([e63d054](https://github.com/KaranocaVe/CtrlShiftEsc/commit/e63d0547b3d45bcc768b19cb831406d58012afe5))


### Bug Fixes

* **ui:** prefer authentic Windows 11 per-language UI fonts across all OSes ([c5de24f](https://github.com/KaranocaVe/CtrlShiftEsc/commit/c5de24f45e7a7f2267a24caa6c806df431b459c1))
* **ui:** promote locale-matched CJK/Latin font stacks on macOS and Linux ([a7b4e23](https://github.com/KaranocaVe/CtrlShiftEsc/commit/a7b4e2347dd2b7c085c968a4d24ca60bad2f45c3))

## [0.13.6](https://github.com/KaranocaVe/CtrlShiftEsc/compare/v0.13.5...v0.13.6) (2026-12-30)


### Bug Fixes

* **ui:** render pre-rasterized stock icons at 96 DPI to prevent quadrant cropping ([7c86fa4](https://github.com/KaranocaVe/CtrlShiftEsc/commit/7c86fa4f9d6d3c635fa84316a40d4efe7dbc31b3))

## [0.13.5](https://github.com/KaranocaVe/CtrlShiftEsc/compare/v0.13.4...v0.13.5) (2026-12-30)


### Bug Fixes

* **ui:** keep headless icon test theme-distinct on Windows ([79a8206](https://github.com/KaranocaVe/CtrlShiftEsc/commit/79a8206f86ba467aedbab00faf798bbd9414707c))


### Performance Improvements

* **ui:** eliminate interactive motion jank with in-place virtualization ([01ac5d9](https://github.com/KaranocaVe/CtrlShiftEsc/commit/01ac5d9aa8138f64a0e541a244bd446bd47c1f1d))
* **ui:** optimize GUI hot paths and complete Avalonia 12 desktop integration ([0532bd3](https://github.com/KaranocaVe/CtrlShiftEsc/commit/0532bd3873a8171c8544e3e3ecebc412d992b0ae))

## [0.13.4](https://github.com/KaranocaVe/CtrlShiftEsc/compare/v0.13.3...v0.13.4) (2026-12-30)


### Bug Fixes

* **ui:** achieve multi-round Win11 25H2 pixel-level and interactive parity ([df1c75d](https://github.com/KaranocaVe/CtrlShiftEsc/commit/df1c75da54090bcdf9489da8f26493864df62bde))
* **ui:** dynamically omit trailing cell divider on rightmost visible Details column ([4ced5fa](https://github.com/KaranocaVe/CtrlShiftEsc/commit/4ced5fa457d047e0378926ac109deaac8a4b0213))

## [0.13.3](https://github.com/KaranocaVe/CtrlShiftEsc/compare/v0.13.2...v0.13.3) (2026-12-29)


### Bug Fixes

* **ui:** achieve pixel-level Win11 25H2 parity across all pages, menus, and dialogs ([d8f9359](https://github.com/KaranocaVe/CtrlShiftEsc/commit/d8f9359e396f9a6b26f456b7854335f6b1ea29c9))
* **windows:** guard culture font resource updates on UI thread and scope host probes to live snapshots ([0e8bf84](https://github.com/KaranocaVe/CtrlShiftEsc/commit/0e8bf84ab68bcca25e85f137f462573c5f57dacc))

## [0.13.2](https://github.com/KaranocaVe/CtrlShiftEsc/compare/v0.13.1...v0.13.2) (2026-12-29)


### Bug Fixes

* **ui:** pixel-align Win11 25H2 scrollbars, focus states, empty filter, dialogs, and macOS tiers ([0f82b41](https://github.com/KaranocaVe/CtrlShiftEsc/commit/0f82b415dbbe792af701c099de90911ef202539a))
* **ui:** suppress unwanted Avalonia Fluent2Theme transitions and non-Win11 animations ([f0c600d](https://github.com/KaranocaVe/CtrlShiftEsc/commit/f0c600d45aae10cc205866480db31b56bdd5b888))

## [0.13.1](https://github.com/KaranocaVe/CtrlShiftEsc/compare/v0.13.0...v0.13.1) (2026-12-28)


### Bug Fixes

* **ui:** align Win11 25H2 interactive hover, tooltip, scrollbar, and popup states ([d7bae84](https://github.com/KaranocaVe/CtrlShiftEsc/commit/d7bae84f8e39abd684aa26ea8398fc5f6d97e5c5))
* **ui:** align pixel-level Win11 25H2 parity across all 6 micro-audit domains ([915710d](https://github.com/KaranocaVe/CtrlShiftEsc/commit/915710d9d2d7a2b016e8c532e5912911e6ff8a25))

## [0.13.0](https://github.com/KaranocaVe/CtrlShiftEsc/compare/v0.12.2...v0.13.0) (2026-12-27)


### Features

* **core:** implement cross-platform Rust telemetry core, OS providers, and cse-cli ([bdddbc8](https://github.com/KaranocaVe/CtrlShiftEsc/commit/bdddbc806ccfa413b6b858de6125798e48f81adc)), closes [#3](https://github.com/KaranocaVe/CtrlShiftEsc/issues/3)
* **ffi:** implement flat arena C ABI, csbindgen, .NET 10 Managed SDK, and UI foundation ([db7c1bf](https://github.com/KaranocaVe/CtrlShiftEsc/commit/db7c1bf2126eb2eded794ec127bbce4a93aa424f)), closes [#4](https://github.com/KaranocaVe/CtrlShiftEsc/issues/4)
* **i18n:** add 6 languages (zh-TW, ja-JP, ko-KR, de-DE, fr-FR, es-ES) with compiled XAML dictionaries ([b91eb29](https://github.com/KaranocaVe/CtrlShiftEsc/commit/b91eb29504a7ac1326561b81669199ea3b3545f4))
* **macos:** craft Liquid Glass app icon with Apple Icon Composer ([5010f81](https://github.com/KaranocaVe/CtrlShiftEsc/commit/5010f818903d5dc5108777e284c674e12a0594d0))
* **ui,win:** pixel-exact Windows 11 25H2 fidelity overhaul and native telemetry fixes ([237d1f9](https://github.com/KaranocaVe/CtrlShiftEsc/commit/237d1f96083658cae9c1e08756e280f9a3bf19dc))
* **ui:** 200%-zoom component-level Win11 25H2 parity & release v0.5.0 ([6eeac69](https://github.com/KaranocaVe/CtrlShiftEsc/commit/6eeac69581a49a4fe8b8061e83657a946a88464d))
* **ui:** achieve 1:1 Win11 25H2 pixel-diff parity & release v0.4.0 ([ce02f42](https://github.com/KaranocaVe/CtrlShiftEsc/commit/ce02f420c8b199a42e14910e7b93c1e1d4b1ef50))
* **ui:** implement full 8-page Avalonia 12.2 Fluent 2 GUI and desktop host ([72667b2](https://github.com/KaranocaVe/CtrlShiftEsc/commit/72667b2fd5f6bd5b5e95e281bf3345b5b91240d7)), closes [#5](https://github.com/KaranocaVe/CtrlShiftEsc/issues/5) [#6](https://github.com/KaranocaVe/CtrlShiftEsc/issues/6)
* **ui:** v0.3.0 ultra-high-fidelity WinUI 3 controls, Selawik font, Win11 macOS chrome, and fill-height charts ([9ff0ba9](https://github.com/KaranocaVe/CtrlShiftEsc/commit/9ff0ba9abf104c4a69995766e0c897975e54fcc3))
* v0.10.0 native Win11 runtime icons, cross-platform alignment, GUI/Rust perf, WinUI 3 motion & modular refactor ([304ab41](https://github.com/KaranocaVe/CtrlShiftEsc/commit/304ab418b159f74f2d9daae8b4fd7f7d1b449cd7))


### Bug Fixes

* **ci:** add Win32 asInvoker/PerMonitorV2 app.manifest and handle macOS VM GPU capability honestly ([b4305fe](https://github.com/KaranocaVe/CtrlShiftEsc/commit/b4305feb85a66e334102c901a0c14cf15df2755a))
* **i18n:** default to English when minimal POSIX C.UTF-8 host reports empty languages ([444b6a1](https://github.com/KaranocaVe/CtrlShiftEsc/commit/444b6a153b6a57c075cd422e576498059c56a958))
* **just:** add [extension('.ps1')] to Windows pwsh shebang recipes ([c0dab2b](https://github.com/KaranocaVe/CtrlShiftEsc/commit/c0dab2b31745abb03c45bb11af81d25edd8bd372))
* **linux:** collapse let-chain in set_desktop_entry_enabled for Rust 2024 clippy ([398b791](https://github.com/KaranocaVe/CtrlShiftEsc/commit/398b791af55a62f38f9304e9f93c22e8874a5d3f))
* **linux:** deduplicate bind-mount disk space, fix ARM64 freq/model/virt, and refine Docker harness ([61b6546](https://github.com/KaranocaVe/CtrlShiftEsc/commit/61b6546ff2dda21ee8f65b49c48772753f773b67))
* **macos:** gate os_version cache field behind aarch64 for x86_64 clippy ([7b86938](https://github.com/KaranocaVe/CtrlShiftEsc/commit/7b869381f7fb6df471f0d073f1c2674f828ff910))
* **packaging:** pass --timestamp=none for ad-hoc macOS codesign to avoid runner clock drift ([e42675a](https://github.com/KaranocaVe/CtrlShiftEsc/commit/e42675afa97414005d05ee983b8652e1665445bf))
* **packaging:** resolve Linux deb ICU crash, Windows zip layout, and macOS dylib install_name ([a8da791](https://github.com/KaranocaVe/CtrlShiftEsc/commit/a8da7910da6e5314f487e68dcc376d1e2ea5c28d))
* **packaging:** strip upstream dylib CMS signatures before macOS ad-hoc codesign ([4c035c9](https://github.com/KaranocaVe/CtrlShiftEsc/commit/4c035c95ea655167d81cba7d18b15de1fb6e16d3))
* resolve interactive UI, window chrome, table, dialog, and OS backend bugs (v0.8.0) ([e50d365](https://github.com/KaranocaVe/CtrlShiftEsc/commit/e50d365f82760248892e9ef3935bf2a3384fc5be))
* **security:** upgrade Microsoft.Data.Sqlite/SQLitePCLRaw against GHSA-2m69-gcr7-jv3q and fix CI cargo-deny ([36153eb](https://github.com/KaranocaVe/CtrlShiftEsc/commit/36153eb66ec2c3582bc196a494fa1b2dcdfce395))
* **ui:** fix clipped tree chevrons, align Win11 tree geometry, and eliminate scroll drift on expand ([626e188](https://github.com/KaranocaVe/CtrlShiftEsc/commit/626e18803fd1d54cf2a42bed8f551034e7b3b675))
* **ui:** fix system language detection, closed chart leading edges, and interaction jitter (v0.12.1) ([d94aa71](https://github.com/KaranocaVe/CtrlShiftEsc/commit/d94aa717a267a1facc9b05c38aa8c570b5093aec))
* **ui:** tile-by-tile Win11 fidelity & Avalonia 12 template micro-audit ([7f89f6e](https://github.com/KaranocaVe/CtrlShiftEsc/commit/7f89f6ef71869f13db9d9c91831e1aa1ecc331ee))
* **windows:** guard XAML fields against null during Win32 InitializeComponent callbacks ([ed48369](https://github.com/KaranocaVe/CtrlShiftEsc/commit/ed48369d91345a21aaabb3e297574d944af015e4))
* **windows:** WTS SID process users, strict Appx exe matching, SCM user-template filter, Regular page titles ([3fd8f35](https://github.com/KaranocaVe/CtrlShiftEsc/commit/3fd8f351ef8264ee5301528e88fa395442c61220))


### Performance Improvements

* **release:** enable R2R + partial trim, Windows single-file exe, DMG-only macOS, and Homebrew Tap sync ([a7a295a](https://github.com/KaranocaVe/CtrlShiftEsc/commit/a7a295af1bef025dde41be1ff4461b73db510c43))

## [0.12.2](https://github.com/KaranocaVe/CtrlShiftEsc/compare/v0.12.1...v0.12.2) (2026-12-27)


### Bug Fixes

* **i18n:** default to English when minimal POSIX C.UTF-8 host reports empty languages ([444b6a1](https://github.com/KaranocaVe/CtrlShiftEsc/commit/444b6a153b6a57c075cd422e576498059c56a958))
* **ui:** fix clipped tree chevrons, align Win11 tree geometry, and eliminate scroll drift on expand ([626e188](https://github.com/KaranocaVe/CtrlShiftEsc/commit/626e18803fd1d54cf2a42bed8f551034e7b3b675))
* **ui:** tile-by-tile Win11 fidelity & Avalonia 12 template micro-audit ([7f89f6e](https://github.com/KaranocaVe/CtrlShiftEsc/commit/7f89f6ef71869f13db9d9c91831e1aa1ecc331ee))

## [0.12.1] - 2026-12-27

### Fixed
- **Reliable Cross-Platform System Language Detection (`SystemLanguageDetector`):**
  - Replaced `CultureInfo.InstalledUICulture` with live native OS preferred-language queries: macOS CoreFoundation `CFPreferencesCopyAppValue("AppleLanguages")` + `CFLocaleCopyPreferredLanguages()` (respecting macOS Display Language and per-app overrides instead of Region `AppleLocale` or terminal `LANG`), Windows `GetUserPreferredUILanguages(MUI_LANGUAGE_NAME)` (respecting active Windows Display Language packs instead of base install language), and Linux `LC_ALL` → `LANGUAGE` → `LC_MESSAGES` → `LANG` precedence.
  - Added full ordered preferred-language fallback matching (`TryMatchSupportedLanguage`), tag normalization (`_`, `.UTF-8`, `@modifier`, `zh-CHT`, `cmn`, `yue`), live OS language refresh on window activation (`RefreshSystemLanguageIfNeeded`), tray menu hot-relocalization, `MetricFormatter` thread-safe culture binding, and `CFBundleLocalizations` in macOS `Info.plist`.
- **Windows 11 Performance Graph Closed Leading Edge:**
  - Updated `SkiaChartPrimitives.BuildSeriesPaths` and fallback chart renderers (`TelemetryChartControl`, `MultiCoreGridControl`) to close the leading edge cleanly down to `(slot - 1, plotBottom)` when prior history slots are empty (`slot > 0` and first reading > 0), matching official Windows 11 Task Manager `ChartView` across CPU, Logical Processors, Memory, Disk, Network, GPU, and sidebar sparklines without bleeding across the empty left baseline or distorting pause gaps.
- **Eliminated UI Interaction Jitter & Animation Frame-0 Flashes:**
  - Replaced imperative `Avalonia.Animation` (`FillMode.None`) transitions with a VSync-locked `FrameAnimator` (`TopLevel.RequestAnimationFrame`) that commits `progress = 0` synchronously, eliminating Frame-0/end-frame flashes and supporting mid-flight interruption across the connected `NavRailView` selection pill, page transitions, overlay drawer, Performance detail pane, and `NotificationBanner`.
  - Replaced moving-`Thumb` `DragDelta` column resizing in `Processes`, `Details`, and `Services` with stationary-coordinate `ColumnResizeHelper` for smooth 1:1 cursor tracking with zero feedback oscillation.
  - Stabilized Performance KPI columns with fixed `MinWidth` slots to prevent 1-second horizontal shifting, prevented `NavRailView` expand/collapse label reflow & vertical pill cancellation, added deterministic `Pid`/`RowKey`/`Key` sort tie-breakers in `ProcessesViewModel` and `ServicesViewModel`, and fixed overlay `ScrollBar` thumb hover clipping.

## [0.12.0] - 2026-12-26

### Added
- **Homebrew Tap for macOS (`KaranocaVe/homebrew-tap`):**
  - Install and upgrade via `brew install --cask karanocave/tap/ctrlshiftesc` (supports both Apple Silicon and Intel Macs with automatic quarantine clearing and `zap` cleanup).
  - Added `just update-tap` recipe and automated tap sync hook in `.github/workflows/release.yml`.
- **6 New Languages (8 Languages Total):**
  - Added full Windows 11 Task Manager localization for **繁體中文 (`zh-TW`)**, **日本語 (`ja-JP`)**, **한국어 (`ko-KR`)**, **Deutsch (`de-DE`)**, **Français (`fr-FR`)**, and **Español (`es-ES`)** alongside `en` and `zh-CN` (395/395 keys each), compiled XAML `ResourceDictionary` classes, expanded OS CJK font fallbacks, and automatic system-locale matching.
- **Single-File Standalone Windows `.exe`:**
  - Windows releases (`CtrlShiftEsc-win-x64.exe`, `CtrlShiftEsc-win-arm64.exe`) are now published as single self-contained compressed executables (`PublishSingleFile=true`, `IncludeNativeLibrariesForSelfExtract=true`, `IncludeAllContentForSelfExtract=true`, `EnableCompressionInSingleFile=true`) with `NATIVE_DLL_SEARCH_DIRECTORIES` resolution.
- **README Scenic Showcases, Animated Curtain Comparison, One-Click Downloads & Star History:**
  - Added macOS desktop scenes, 30fps animated WebP Light⟷Dark curtain comparisons, permanent `releases/latest/download/` one-click download buttons, and theme-aware Star History charts.

### Changed
- **Faster Startup & Smaller Binaries:**
  - Enabled `.NET` `PublishReadyToRun=true`, `PublishTrimmed=true` (`TrimMode=partial`), `SatelliteResourceLanguages=en`, `BuiltInComInteropSupport=false`, source-generated JSON serialization (`AppSettingsJsonContext` & `DiagnosticsJsonContext`), and Rust release `lto = "thin"`, `codegen-units = 1`, `strip = "symbols"`.
- **Streamlined Release Artifacts & Permanent URLs:**
  - macOS releases now ship `.dmg` only (`CtrlShiftEsc-osx-arm64.dmg`, `CtrlShiftEsc-osx-x64.dmg`; removed duplicate `.app.tar.gz`).
  - Standardized release asset filenames across macOS, Windows, and Linux so `releases/latest/download/<asset>` links remain permanently valid.

## [0.11.0] - 2026-12-26

### Added
- **macOS Liquid Glass App Icon (Apple Icon Composer):**
  - Created layered Icon Composer source bundle (`assets/icons/CtrlShiftEsc.icon`) derived from `assets/icons/app-icon.svg` with native macOS Default, Dark, and Tinted Liquid Glass appearances, compiled via Xcode `actool` into `src/CtrlShiftEsc.App/Assets/Assets.car` + squircle fallback `CtrlShiftEsc.icns` and wired with `CFBundleIconName` + `CFBundleIconFile` in macOS `.app` packaging.
- **Unified `just` Workflow & Repository Governance:**
  - Replaced all ad-hoc packaging, Docker, benchmark, and asset scripts with a single cross-platform root `justfile` (`bash` on Unix, `pwsh` on Windows), migrated `.github/workflows/ci.yml` and `.github/workflows/release.yml` onto `just` with Node 24 actions, least-privilege release permissions, and pre-release `just verify-version` gating.
  - Added `.editorconfig`, `.gitattributes`, `.github/CODEOWNERS`, `.github/release.yml`, `.github/ISSUE_TEMPLATE/config.yml`, MSBuild `NuGetAudit` (`NuGetAuditMode=all`), and grouped Dependabot configuration.

### Fixed
- **Linux `.deb` Missing `libicu` Dependency & Launcher Icon:** Added `libicu76 | libicu74 | libicu72 | libicu70 | libicu67 | libicu66` to `DEBIAN/control` `Depends:` (fixing immediate `.NET 10` `SIGABRT` on minimal Debian/Ubuntu systems without ICU), installed `/usr/share/icons/hicolor/scalable/apps/ctrlshiftesc.svg`, and added `Icon=ctrlshiftesc` + `StartupWMClass=CtrlShiftEsc` to `ctrlshiftesc.desktop`.
- **Windows Portable `.zip` Archive Layout:** Wrapped published binaries in a single top-level `CtrlShiftEsc-<version>-<rid>/` directory instead of extracting 230 loose files into the target folder.
- **macOS Native Library `LC_ID_DYLIB` Path & Debug Symbols:** Set `@rpath/libctrlshiftesc_core.dylib` at link time in `core/crates/ffi/build.rs` (eliminating leaked CI runner build paths) and enabled `strip = "debuginfo"` in `[profile.release]`.

### Changed
- Refreshed `README.md` and `README.zh-CN.md` with real live Retina 2x macOS screenshots (`Apple M5` / `Metal` / `Unified memory`) and a lighter, user-first overview.
- Updated `nix` to `0.32.0`, `Microsoft.Data.Sqlite` to `11.0.1`, `Microsoft.NET.Test.Sdk` to `18.13.0`, and `xunit.runner.visualstudio` to `4.0.2`.

## [0.10.0] - 2026-12-26

### Added
- **Runtime Windows 11 Native System Icon Extraction & Upgraded Cross-Platform MIT Icon Assets:**
  - Added runtime Windows system icon loading in `NativeIconProvider.Windows.cs` via `SHGetStockIconInfo(SIID_APPLICATION)` and `ExtractIconExW("Taskmgr.exe", 0/2)` so Windows builds automatically display the user's authentic Windows 11 Task Manager app icon, default executable icon, and double-gear Services icon without committing any copyrighted Microsoft binaries into the MIT repository.
  - Added dedicated Light & Dark `ThemeDictionaries` for clean-room MIT `CseDefaultExeIcon` and `CseServiceGearIcon` (plus shared `CseAppIconImage` and antialiased `CreateAppWindowIcon()` for window/tray icons) so macOS and Linux match Windows 11 25H2 silhouettes cleanly in both themes.
  - Upgraded `Icon.RunNewTask.Regular`/`Filled` (crisp 3-cell L-grid with open `+`), `Icon.UserAvatar.Filled`, clockwise `Icon.Refresh.Regular`, `Icon.SignOut.Regular`, `Icon.Options.Regular`, `Icon.Window.Regular`, and `Icon.CheckmarkTick.Filled`.
- **Official Windows 11 25H2 WinUI 3 Fluent 2 Animations (`MotionPolicy` + `FluentMotion.axaml`):**
  - Added `NavRailView` with a single connected `3×16` accent selection indicator pill that glides and vertically stretches across all 7 navigation items and footer **Settings** (`240ms`, `cubic-bezier(0.1, 0.9, 0.2, 1.0)`), plus smooth persistent rail width transition (`48 ↔ 240 DIP`, `180ms`) and cancellable horizontal slide-in/out for the compact/minimal Overlay Drawer (`200ms`/`150ms`).
  - Added WinUI 3 page entrance slide+fade (`14 → 0 DIP`, `200ms`), Performance tile switch entrance (`8 → 0 DIP`, `150ms`), `NotificationBanner` entrance (`-8 → 0 DIP`, `160ms`), single-chevron smooth rotation (`0° ↔ 90°` in Processes/Users trees with `VirtualizedChevronBehavior` container-recycle suppression; `0° ↔ 180°` in Settings expanders), SearchBox `ScaleX` focus underline reveal (`167ms`), titlebar active/inactive fade (`120ms`), and compositor-safe hover/pressed micro-transitions — cleanly disabled under headless tests, CLI automation, and OS reduced-motion settings.

### Changed
- **Cross-Platform Rendering, Font, DPI, and Chrome Alignment (Windows / macOS / Linux):**
  - Normalized `CseSectionFontWeight` to `FontWeight.SemiBold` across all platforms (fixing Selawik missing-500 weight fallback), added explicit `LineHeight="16"` on `.metric`/`.mono`, applied `WindowPlatformHelper.ApplyPlatformRenderingDefaults` (`UseLayoutRounding="True"` + Windows `SubpixelAntialias` / macOS+Linux `Antialias`) across `MainWindow` and all 4 dialogs, aligned `MemoryCompositionBar` borders/dividers to `1px` physical hairlines, added global-matrix `SKCanvas.TotalMatrix` physical pixel snapping + Latin-first/CJK-fallback typefaces in `SkiaChartPrimitives`, attached 8-edge client-side `BeginResizeDrag` handles on non-Windows `BorderOnly` chrome, gated Linux `CornerRadius` cleanly on RGBA alpha, synced Dark accent heatmap stops, and hid the Windows-only `UAC virtualization` column on macOS and Linux.
- **GUI, Chart, Icon, and Rust Telemetry Performance Overhaul:**
  - Implemented active-tab gating across `MainWindowViewModel`, `PerformanceViewModel`, and `PerformanceView` (keeping 60s `RingSeries` live while eliminating hidden-tab table rebuilds, hidden detail pane bindings, off-screen chart invalidations, and per-tick visual-tree walks).
  - Upgraded `CollectionReconciler` to an O(N log N) Longest Increasing Subsequence (LIS) anchor reconciler emitting the theoretical minimum `Move` operations while preserving pinned selection identity; fixed unbounded `_cache` growth in `DetailsViewModel`, `ServicesViewModel`, and `StartupAppsViewModel`; moved `AppHistory` accumulation off the UI thread into single-lock mutable batches; switched `NativeIconProvider` to delta-payload `IconsBatchUpdated`, true LRU eviction, in-process macOS `bplist00` + streamed `.icns` parsing (zero `/usr/bin/plutil` subprocesses), and cached Linux XDG icon lookup; eliminated UI-thread `File.Exists`/`RegGetValueW` in `StartupAppsViewModel`, comparator `.ToLowerInvariant()` allocations in `ServicesViewModel`, redundant `ArenaReader` dictionary allocations, hover-jitter invalidations in `TelemetryChartControl`, and per-cell `Save/ClipRect/Restore` + unbatched gridlines in `MultiCoreGridControl`.
  - Optimized Rust polling across all 3 platforms: persistent reusable `NtQuerySystemInformation` buffer, per-`(pid, start_time_ns)` static metadata caching, partitioned 3-query `PdhCollector` respecting `SamplingMask`, 30s TTL Windows SCM service config cache, mtime-keyed macOS launchd/startup `PlistCache`, `rusage_v6` `EPERM` memoization, and single-read Linux `/proc/stat`, `/proc/meminfo`, and non-duplicate `/proc/{pid}/io` scans.
- **Engineering Structure & Modularization:**
  - Split oversized C# and Rust monoliths into focused modules (`NativeIconProvider.{cs,Windows,MacOs,Linux}`, `NavRailView`, `NotificationBanner`, `SkiaChartPrimitives`, `ProcessMetricsFormatter`, `ProcessesViewModel.{cs,TreeBuilder}` + `ProcessRowViewModel`, `PerformanceViewModel.{cs,Details,Formatting}` + `PerformanceTileViewModel`, `MainWindowViewModel.{cs,Polling}`, `Views/Performance/{Cpu,Memory,Disk,Network,Gpu}DetailView`, Rust `windows/`, `macos/`, `linux/`, `cli/format.rs`, and shared `common::collect_descendants_bottom_up`) and pruned dead styles, converters, and phantom notice entries.

## [0.9.0] - 2026-12-26

### Added
- **Deep Windows 11 & Cross-Platform Telemetry Parity (Backward-Compatible ABI v1.0 Extensions):**
  - Enabled `SeDebugPrivilege`, `NtQuerySystemInformation(SystemProcessIdInformation = 88)` + DOS device path resolution, `OpenProcessToken` (`TokenUser` + cached `LookupAccountSidW`, `TokenElevation`, `TokenVirtualizationAllowed`/`Enabled`), `GetFileVersionInfoExW(FILE_VER_GET_LOCALISED | FILE_VER_GET_NEUTRAL)` with active UI language preference, `GetPackageFullName` + `AppxManifest.xml` + `SHLoadIndirectString`, `NtSystemThreadInformation` suspended-thread detection (`LockApp.exe` → `Suspended`), and `IsWow64Process2` 32-bit WOW64 detection (`(32 bit)` / `(32 位)` suffix).
  - Added SMBIOS Type 16/17 memory hardware discovery (`GetSystemFirmwareTable(RSMB)` for slots, speed, form factor), `GetSystemTimes` real CPU user/kernel split, `IOCTL_DISK_GET_LENGTH_INFO` raw disk capacity vs `Formatted` bytes, `SystemPageFileInformation` (`Page file: Yes/No`), dynamic system drive detection, SCM `SERVICE_USER_SERVICE` (`0x40`) + `ERROR_MORE_DATA` multi-chunk enumeration + `QueryServiceConfig2W` description fallback, global-first IPv6 sorting, real `cpu_time_ms` across all OSes, and x86_64 Hyper-V root-partition bare-metal discrimination.
  - Added `UAC virtualization` column (`Not allowed` / `Disabled` / `Enabled`) and `Memory (active private)` header to **Details**, native OS file properties sheet (`ShellExecuteExW("properties")` on Windows, Finder Get Info on macOS) on **Startup apps** and **Process Properties**, Windows Appx/SystemApps `Square44x44Logo` & 1bpp monochrome icon extraction, and shared `TableRightClickHelper` (right-click selects unselected rows, cancels on blank space/tier headers, and auto-closes popups on page switch).

### Changed
- **Visual, Chart, Font, and Interaction Fidelity Overhaul:**
  - Replaced bloated `1.25 DIP` strokes and round-cap `[4,3]` dashes in `TelemetryChartControl` / `MultiCoreGridControl` with crisp DPI-aware ~`1px` hairlines (`MathF.Max(onePx, 0.85f)`), dense fine `[2,2]` butt-cap dashed lines, `90%` top-right throughput scale reference line + clean haloed label (`450 KB/s`), real UI `SKTypeface`, and distinct deeper fill + dashed boundary for CPU Kernel Times.
  - Promoted `"Segoe UI, Microsoft YaHei UI"` + DirectWrite ClearType (`TextOptions.SetTextRenderingMode(..., SubpixelAntialias)`) on Windows and overrode `ContentControlThemeFontFamily` globally across all OSes; tightened vertical dashed legend bars (`1.5px` / `1.2,1.2`), removed double-stacked semi-transparent nav/command fills, removed unwanted CommandBar vertical dividers across all pages, centered TitleBar search box, inset the `3×16` active nav pill, replaced the dark Overlay Drawer scrim with transparent WinUI 3 light-dismiss, preserved open Overlay Drawer across subtle Compact-mode resizes, and rendered `14×14` gear icons on every **Services** row (moving `Open Services` into `•••` to prevent clipping).
  - Eliminated misleading telemetry fallbacks: stopped tinting unavailable (`—`) heatmap cells blue, hid Memory Slots when unavailable instead of showing `"None"`, hid fake `"0.0 s"` BIOS time when unavailable, stopped polluting Details `Description` with raw `CommandLine`, formatted integer CPU caches cleanly (`768 KB`, `24 MB`), displayed VM `Virtual processors` & `Virtual machine: Yes`, fixed priority radio checkmarks & Efficiency mode checkmarks in ContextMenus, and expanded `ProcessPropertiesDialog` to `660 DIP` so binary path & command line are unclipped.

## [0.5.0] - 2026-12-26

### Changed
- **200% Native Component-Level Forensic Parity with Windows 11 25H2 (`Taskmgr.exe` Build `26200.10253`):**
  - **Navigation Rail Icons:** Kept all 8 navigation icons as crisp thin Regular outlines even when selected (`NavItemViewModel.ActiveIcon`), eliminating heavy solid filled-blob selection states, and replaced the `Processes` nav icon with a clean-room MIT 3-cell L-shaped rounded grid matching Win11 25H2 (`scripts/sync-fluent-icons.py` + `FluentIcons.axaml`).
  - **Title Bar, Search Box & Command Bar:** Aligned SearchBox magnifying glass spacing (`Margin="12,0,12,0"`), refined `46×32` caption glyphs to `0.95px` layout-rounded hairlines (`#D8000000` Light / `#FFFFFFFF` Dark), promoted CommandBar buttons to `14px Regular`, eliminated double-faded Light-mode disabled buttons (single-pass `#9A9A9A` Light / `#6E6E6E` Dark), and restored authentic `1×22` CommandBar vertical dividers (`Processes`, `Startup apps`, `Users`, `Details`, `Services`) plus concise `重启` (`zh-CN`).
  - **Exact `SysListView32` Fixed Resizable Column Geometry Across All 6 Tables:** Replaced `*`-stretched first columns with Win11 UIA-measured left-aligned pixel column widths + trailing empty canvas (`Processes`: `360/120/73/73/73/73` with optional GPU/Power columns & `0%`/`0 MB/秒`/`0 Mbps` zero formatting; `App history`: `198/107/107/107` with `0 MB` zeros; `Startup apps`: `215/150/100/100` + `上次 BIOS 所用时间`; `Users`: `215/120/73/73/73/73` collapsed by default with user avatar badge; `Details` & `Services`: compact `26 DIP` headers, `19 DIP` rows, left-aligned `PID`, zero data-row vertical gridlines, and `Details` default A→Z Name sort).
  - **Performance Sidebar, 10×20 Chart Grid & Complete `zh-CN` Localization:** Upgraded sidebar tile titles to `16px Regular` top-aligned beside `60×42` sparklines, stripped trailing `\` on Windows drive names (`Disk 0 (C:)`), localized network tile rates (`发送: 0 接收: 0 Kbps`) & disk latency/speed (`毫秒` / `KB/秒` / `MB/秒`) & `Memory pressure` / `File system` / `Mount` labels, set main chart grids to exact Win11 `10×20` (`4×10` multi-core), and aligned `MemoryCompositionBar` to `50 DIP`.
  - **Settings Controls:** Matched exact `32 DIP` visual `ComboBox` height (`MinWidth="136"`), softened dark/light Mica card fills (`#0DFFFFFF`/`#CCFFFFFF`) and `18×18` `CheckBox` strokes, aligned `Other options` icon to `Icon.Details.Regular`, and matched `zh-CN` speed labels (`高`/`常规`/`低`/`已暂停`).

## [0.4.0] - 2026-12-26

### Added
- **Clean-Room MIT 3-Band Layered Blue Waveform Card App Icon (`scripts/generate-app-icon.py`):**
  - Replaced the monitor-with-stand app icon with a clean-room MIT-licensed 3-band double-wave rounded card (`assets/icons/app-icon.svg`, `src/CtrlShiftEsc.App/Assets/CtrlShiftEsc.ico` at 16–256px, `src/CtrlShiftEsc.App/Assets/CtrlShiftEsc.icns` wired into `packaging/macos/bundle.sh` via `CFBundleIconFile`, and `16×12` DIP titlebar vector at `x=15` DIP).
- **Windows 11 25H2 (Build `26200.10253`) Ground-Truth Pixel-Diff Parity Across All 8 Pages:**
  - Measured live `2360×1480` (200% DPI) native `Taskmgr.exe` screenshots + UI Automation bounding trees across Dark & Light themes and eliminated structural, chrome, color, icon, and typography diffs (final live Windows 11 25H2 200% DPI MAE: `Title 3.2–5.3`, `CommandBar 2.2–4.9`, `Startup 2.9–3.1`, `Performance 4.8–6.0`, `Settings 6.5–6.7`).
  - **Full-Sheet Seamless Windows 11 DWM Mica & Top-Aligned `46×32` Caption Buttons:** Enabled `WindowDecorations.BorderOnly` + `DwmExtendFrameIntoClientArea(-1)` + `DWMSBT_MAINWINDOW` on Windows and `46×32` top-aligned `— □/❐ ×` caption buttons across Windows, macOS, and Linux (Title MAE reduced from `21.3` to `3.2`).
  - **Exact `52` DIP Titlebar, Hidden Search on Performance/Settings, & Compact `48` DIP Rail Default:** Updated titlebar height to `52` DIP (`x=57` title text), centered `MaxWidth="400"` `FilterControl` at exact Win11 coordinates and completely hid it on **Performance** and **Settings**, removed the separator above **Settings** in the nav rail, switched the default startup rail width to `48` DIP compact icon strip (toggleable to `240` DIP via `≡`), and updated Light Accent to `#0067C0`.
  - **Neutral `#757575` Performance Chart Frames & Authentic Memory Composition Bar:** Updated `TelemetryChartControl` and `MultiCoreGridControl` to draw neutral `#757575` `1px` outer frames across all charts & sparklines (preserving colored curves and translucent fills), removed the vertical hairline inside the Performance `GridSplitter`, set sidebar width to `218` DIP with crisp `CornerRadius="0"` selected tiles (`#272727`/`#F6F6F6`), matched `MemoryCompositionBar` (`#0F1D34` Dark / `#C9E1FF` Light `In use` + clean canvas compartments separated by `1px` Memory accent dividers), added trailing colons on hardware specs, and localized CPU `Temperature` / `Load average`.
  - **Continuous Tier 1+ Heatmap Across Processes, Users, & App History:** Calibrated System Accent heatmap stops (`#11243E`/`#08336E` Dark, `#D6F1FF`/`#9CDDFF` Light) and shaded all data rows from Tier 1+ with zero horizontal row borders and crisp `1px` vertical column hairlines (`#233C5F`/`#B3D7E9`), removed chevrons from Processes tier headers (`38` DIP, `16px Regular` primary text `#1A1A1A`/`#FFFFFF`), aligned **Users** to the exact 6-column Win11 layout (`User | Status | CPU | Memory | Disk | Network`) with localized session statuses, and added `16×16` app icons + Tier 1+ heatmaps to **App history**.
  - **Startup Apps, Details, Services, & UIA-Calibrated Settings:** Added the right-aligned `Last BIOS time` / `Last boot time` strip and `Properties` CommandBar button to **Startup apps**, two-digit integer CPU formatting (`00`, `02`, `15`) to **Details**, `12×12` gear icons + `22` DIP compact rows to **Services**, synced exact Win11 MIT Fluent icons (`PulseSquare`, `Gauge`, `Prohibited`, `LeafTwo`, `AppsAddIn`, `AppsSettings`, `PersonProhibited`, `SlideText`), and reordered **Settings** (`Appearance` → `General` → `Display & platform` → `Diagnostics & data` → `About`) with exact UIA spacing (`Spacing="8"`, `MinHeight="69"`, `49` DIP expander rows, and subtitles on `Window management` / `Other options`).

## [0.3.0] - 2026-12-26

### Added
- **Authentic WinUI 3 Control Theme (`src/CtrlShiftEsc.UI/Design/WinUI3Controls.axaml`):**
  - Pixel-accurate WinUI 3 `ControlElevationBorderBrush` / `AccentControlElevationBorderBrush` vertical bevel strokes (bottom bevel in Light, top specular highlight in Dark).
  - Custom WinUI 3 control templates and styles across `Button` / `Button.accent`, `ComboBox` & `ComboBoxItem` (with the signature `3×16` vertical Accent selection pill and `CornerRadius="8"` shadow popup), `20×20` `CornerRadius="4"` `CheckBox`, `MenuFlyoutPresenter` / `ContextMenu` / `MenuItem`, `ToolTip`, auto-expanding thin overlay `ScrollBar` (`2px` resting → `6px` hover pill), and two-tone WinUI 3 `ContentDialog`s (`RunNewTaskDialog`, `ConfirmActionDialog`, `AffinityDialog`, `ProcessPropertiesDialog`).
- **Windows 11 Desktop Experience on macOS & Linux (Default `Windows11` Chrome + Optional `Native` Toggle):**
  - Bundled **Microsoft Selawik `1.01`** (`OFL-1.1`, Microsoft's official open-source metric-identical Segoe UI twin) in `src/CtrlShiftEsc.UI/Assets/Fonts/` for macOS & Linux while automatically promoting native optical `Segoe UI Variable Display/Text/Small` on Windows.
  - Default `WindowChromeStyle = Windows11` on macOS & Linux using `WindowDecorations.BorderOnly`, crisp `1px` DWM-style outer window border, subtle Bloom-tinted Mica ambient backdrop gradient (`CseMicaBackdropBrush`), top-left `18×18` multi-layered vector Task Manager monitor-with-waveform app icon at `x=16` DIP directly over the navigation rail, and pixel-exact `46×46` top-right Windows 11 `— □/❐ ×` caption buttons (with `#C42B1C` red Close hover). Users on macOS/Linux can switch live to `Native platform` traffic lights in **Settings → Appearance → Window title bar style** (automatically hidden on Windows, where native DWM `— □ ×` & Snap Layouts remain untouched).
- **Interactive Resizable Table Columns & Expanded MIT Fluent Icon Set:**
  - Added interactive draggable `Thumb.col-resizer` column splitters across **Processes**, **Details**, and **Services**, plus a sortable **Description** column on **Details** surfacing PE `FileDescription` / bundle names.
  - Expanded `scripts/sync-fluent-icons.py` to 52 icon pairs (`104` MIT `microsoft/fluentui-system-icons` `StreamGeometry` paths) including `RunNewTask` (`Add Square`), `Palette` (`Color`), `WindowMultiple`, `Options`, `OpenExternal`, `Disconnect`, `Heatmap` (`Data Bar Vertical`), `Laptop`, and `CheckmarkTick`.

### Changed
- **Dynamic Full-Height Performance Charts:** Converted all 5 Performance detail panes (`CPU`, `Memory`, `Disk`, `Network`, `GPU`, including `MultiCoreGrid` and 2×2 GPU engines) from fixed-height `StackPanel`s into viewport-filling star-sized `Grid`s, eliminating empty bottom space while preserving smooth scrolling on compact windows.
- **Native `SysListView32` & Processes Table Cleanliness:**
  - Moved `7×7`/`8×8` sort chevrons to top-center across all 6 data tables (**Processes**, **Users**, **Details**, **Services**, **Startup apps**, **App history**).
  - Removed vertical gridlines from unshaded data rows across all tables (keeping crisp `1px` vertical dividers strictly in column headers, plus crisp `1px` right/bottom tile outlines exclusively on shaded heatmap cells so active rows read as distinct Win11 tiles).
  - Upgraded **Processes** tier group headers (`Apps`, `Background processes`, `Windows processes`) to clean full-span rows with clickable expand/collapse chevrons and zero slicing dividers.
  - Refined **Settings** `SettingsExpander` child rows to secondary surface tint (`CseCardSecondaryBrush`) and fixed disabled CommandBar button icon opacity inheritance.

## [0.2.0] - 2026-12-26

### Added
- **Cross-Platform Native Application Icons (`NativeIconProvider`):**
  - Windows: Dedicated STA worker extracting crisp 32×32 HiDPI icons via `ExtractIconExW` + `SHGetFileInfoW` + `GetDIBits` across Processes, Details, Startup Apps, and Users.
  - macOS: Pure-managed `.app` `Info.plist` + `.icns` PNG chunk decoder.
  - Linux: XDG `hicolor` / `pixmaps` icon lookup.
  - Embedded multi-resolution (16–256px) original Fluent 2 `CtrlShiftEsc.ico` application icon for Windows Taskbar, Alt-Tab, and process listings.
- **Unprivileged Complete Windows Telemetry (`core/crates/platform/src/windows.rs`):**
  - Switched process enumeration to `NtQuerySystemInformation(SystemProcessInformation)` with compile-time layout assertions (`size_of` / `offset_of!`), exposing real Working Set, Private Working Set, Handles, Threads, kernel `BasePriority`, CPU %, and Disk I/O for `SYSTEM`/PPL processes without requiring elevation.
  - Added cached PE `FileDescription` & `CompanyName` extraction (`GetFileVersionInfoW` / `VerQueryValueW`) for friendly process display names and Startup App publishers.
  - Added unprivileged PDH `\Memory\*` page-list counters (`Free & Zero`, `Modified`, `Standby Core/Normal/Reserve`) + `Memory Compression` tracking powering the real 4-segment Windows Memory Composition Bar and `In use (Compressed)`.
  - Added unprivileged `IOCTL_STORAGE_QUERY_PROPERTY` physical disk model & `SSD (NVMe)` detection, `100 - % Idle Time` active-time smoothing, `GetAdaptersAddresses` hardware adapter descriptions & `Ethernet`/`Wi-Fi` classification, DXGI UMD GPU driver version, SCM service `Description` & `svchost -k <group>` extraction, Startup Folder scanning, and full 10-state WTS session status mapping.

### Changed
- **Pixel-Exact Windows 11 25H2 (Build `26200.10253`) Fluent 2 UI Overhaul:**
  - **Window Chrome & NavigationView:** Fixed Avalonia 12 Windows titlebar chrome collision via `WindowDrawnDecorations.TitleBarDecorations` (exact 3-button `— □ ×` on Windows/Linux, `46` DIP titlebar, `12px Regular` title, `MaxWidth="600"` `CornerRadius="4"` search box with `2px` bottom focus bar), moved hamburger toggle into the top of the `240` / `48` DIP navigation rail (`540` / `800` DIP breakpoints, `36` DIP items / `40` DIP pitch, `3×16` `CornerRadius="2"` pill), and separated `#FFFFFF` / `#191919` opaque data page layers from the transparent Mica Settings backdrop.
  - **Performance Charts & Typography:** Adopted the authentic Windows 11 25H2 `ChartView` / `DarkMode::ChartView` accessible color palette (Cyan CPU, Blue Memory `#095BDE`/`#5C9EFA`, Green Disk, Crimson/Rose Network `#BF174F`/`#F5628E`, Violet GPU `#7E13F0`/`#DE68F2`), flat 30%/40% translucent fills, neutral gray `#EBEBEB`/`#2C2C2C` gridlines, opaque `1px` colored borders, resizable `8px` sidebar splitter with `60×45` sparklines, `29px`/`16px`/`21px`/`11px` typography, `52` DIP Memory Composition Bar, `67` DIP secondary charts, `2×32` vertical legend bars, and right-click graph context menus.
  - **Tables & Settings:** Matched `52` DIP `14px SemiBold` command bars and per-page overflow menus, `49` DIP page-matched summary headers (`16px Regular` totals, `12px Regular` `#4C607A`/`#FFFFFF` labels), borderless `28`/`22` DIP rows with `1px` vertical dividers and neutral `#09000000`/`#0FFFFFFF` selection, 6-tier System Accent default heatmap (`1/40/60/80/100%`), and Win11 `SettingsPage` (`MaxWidth="1250"`, Appearance-first, `MinHeight="69"` `24px`-icon cards, collapsible `SettingsExpander`s with `48px` `CheckBox` rows, CLI `--theme`/`--lang` dropdown reflection).
- **Packaging Size Reduction:** Stripped `*.pdb` / `*.dbg` symbol files in `packaging/windows/package.ps1` and `packaging/linux/package.sh` and removed unused `ProDataGrid` NuGet references, trimming ~106 MB of archive bloat.

## [0.1.0] - 2026-12-25

### Added
- **M0 — Research & Architecture:** Source-level backend OSS survey (12 projects), per-metric capability matrix, SPDX license review confirming 100% MIT compatibility, Windows 11 Task Manager parity specs, `THIRD_PARTY_NOTICES.md`, and `ADR-0001`–`ADR-0005`.
- **M1 — Cross-Platform Rust Core & CLI (`core/`):**
  - `ctrlshiftesc-core`: 6-state `MetricAvailability`, `PlatformCapabilities`, `SamplingMask`, `HistoryRing<T>`, `DeltaGuard`, PID-reuse `(pid, start_time_ns)` identity guards, and 3-tier process grouping.
  - `ctrlshiftesc-platform`: Native providers for macOS (Apple Silicon `macmon 0.13` with macOS 27 `AppleCLPC`, `sysctl`, `mach2`, `proc_pid_rusage`, `IOBlockStorageDriver`, `launchd`, `utmpx`), Linux (`procfs`, `/sys`, cgroups v1/v2, ACPI D3-guarded DRM/NVML, XDG autostart, `systemd`), and Windows (`windows 0.101`, unified PDH, DXGI Local/Shared VRAM, `K32GetPerformanceInfo`, `TerminateProcess`, EcoQoS, Registry `StartupApproved`, WTS, SCM).
  - `cse-cli`: Headless CLI for capabilities, system info, JSON/`.csesnap` snapshots, and benchmarks.
- **M2 — Flat Arena C ABI & `.NET 10` Managed SDK:** Single-call 8-byte-aligned binary arena (`ctrlshiftesc-ffi` + `csbindgen 1.9.8`), `catch_unwind` panic firewall, `SafeHandle` lifecycle, zero-copy `ReadOnlySpan<T>` `ArenaReader` (`0.30 ms` median for 815 processes), and `FixtureCoreClient`.
- **M3 & M4 — Avalonia 12.2 Fluent 2 Desktop GUI (`CtrlShiftEsc.UI` + `CtrlShiftEsc.App`):**
  - All 8 pages: Processes (3-tier grouping, expandable app trees, 5-tier heatmaps, `Ctrl`-hold pause), Performance (sparkline sidebar, custom zero-alloc Skia `TelemetryChartControl`, single-canvas `MultiCoreGridControl`, 4-segment `MemoryCompositionBar`), App History (SQLite ledger), Startup Apps, Users, Details, native Services, and Settings.
  - Official `Avalonia.Themes.Fluent2`, 76 build-time MIT Fluent System Icons, Light/Dark themes, and English + Simplified Chinese (`zh-CN`) hot-swap localization.
- **M5 & M6 — Verification, Benchmarks & Packaging:**
  - 7/7 GitHub Actions CI jobs passing across macOS ARM64/x64, Windows x64/ARM64, and Linux x64/ARM64 (`cargo fmt`, `clippy -D warnings`, `cargo deny`, NuGet audit, 16–19 Rust tests, 11 FFI tests, 13 ViewModel & Avalonia Headless Skia visual regression tests).
  - Non-privileged Linux Docker verification suite (`docker/run-linux-tests.sh`), reproducible Apple M5 benchmarks + 16/16 controlled workload checks (`benchmarks/run_benchmarks.py`), and release packaging for macOS (`.app`/`.dmg`), Windows (Portable `.zip`), and Linux (`.tar.gz`/`.deb`).
