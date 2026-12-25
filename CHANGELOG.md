# Changelog

## [0.26.2](https://github.com/container-forest/container-forest/compare/v0.26.1...v0.26.2) (2026-12-25)


### Bug Fixes

* **agent,aggregator:** keep terminals responsive when a capped connection freezes ([5ab5630](https://github.com/container-forest/container-forest/commit/5ab5630ce8e260824273609e8b77c12f93e54e11))
* **agent,aggregator:** keep terminals responsive when a capped connection freezes ([2eee41d](https://github.com/container-forest/container-forest/commit/2eee41d3e22320b6ca2809258330db8307ca66bb))

## [0.26.1](https://github.com/container-forest/container-forest/compare/v0.26.0...v0.26.1) (2026-12-23)


### Bug Fixes

* **aggregator:** accept image updates of other stacks in the same repository ([98b3355](https://github.com/container-forest/container-forest/commit/98b3355aebcf9df2c52fff9f7aa9442857e5e5a7))
* **aggregator:** accept image updates of other stacks in the same repository ([ef4d173](https://github.com/container-forest/container-forest/commit/ef4d173b2bc10a054b5530572c789233ceeecfa3))
* **deps:** update YamlDotNet to 18.1.2 (GHSA-r5w3-c3gf-w53h) ([b62749c](https://github.com/container-forest/container-forest/commit/b62749c040e87ef562d4b6964e6faeaacf4911a6))

## [0.26.0](https://github.com/container-forest/container-forest/compare/v0.25.1...v0.26.0) (2026-12-13)


### Features

* **cli:** protect gives a file's directory its own rule when a wider one disagrees ([#241](https://github.com/container-forest/container-forest/issues/241)) ([f181dee](https://github.com/container-forest/container-forest/commit/f181dee9d5cb2c3c7bbd3cc5cb5e5e570fc05426))


### Bug Fixes

* **cli:** .\app\ and ./app/ give the .sops.yaml rule for app/ ([#242](https://github.com/container-forest/container-forest/issues/242)) ([6deef19](https://github.com/container-forest/container-forest/commit/6deef19c32f8147498f53c046f2567482d4bfc43))

## [0.25.1](https://github.com/container-forest/container-forest/compare/v0.25.0...v0.25.1) (2026-12-11)


### Bug Fixes

* **web:** end tab titles in "Forest", as the PWA's label ([#239](https://github.com/container-forest/container-forest/issues/239)) ([c92bd0e](https://github.com/container-forest/container-forest/commit/c92bd0e6c9fa6621a5b5e17bb9dc1ef5b6c8affe))

## [0.25.0](https://github.com/container-forest/container-forest/compare/v0.24.1...v0.25.0) (2026-12-11)


### Features

* **web:** set the browser tab title from the open page ([#238](https://github.com/container-forest/container-forest/issues/238)) ([437f0c4](https://github.com/container-forest/container-forest/commit/437f0c46a54f6d28951741be2ab22ca858898bc3))


### Bug Fixes

* **web:** let the repository list scroll inside a dialog ([#236](https://github.com/container-forest/container-forest/issues/236)) ([8042ec3](https://github.com/container-forest/container-forest/commit/8042ec3fd911d46bbaf972051e8f12af27530b9f))

## [0.24.1](https://github.com/container-forest/container-forest/compare/v0.24.0...v0.24.1) (2026-12-11)


### Bug Fixes

* **cli:** run the downloaded forest under a name System.CommandLine accepts ([#234](https://github.com/container-forest/container-forest/issues/234)) ([18cd052](https://github.com/container-forest/container-forest/commit/18cd0521c64bbf48a68133bef07de90b0de23897))

## [0.24.0](https://github.com/container-forest/container-forest/compare/v0.23.2...v0.24.0) (2026-12-10)


### Features

* **cli:** forest cli update and forest cli version ([#232](https://github.com/container-forest/container-forest/issues/232)) ([0b030c9](https://github.com/container-forest/container-forest/commit/0b030c92ae8208ad49f6d148ba5c3226842b9984))
* **web:** searchable repository picker for stacks ([#230](https://github.com/container-forest/container-forest/issues/230)) ([4a5767a](https://github.com/container-forest/container-forest/commit/4a5767aeeb82620cad2eb2529164f216b30c546d))

## [0.23.2](https://github.com/container-forest/container-forest/compare/v0.23.1...v0.23.2) (2026-12-10)


### Bug Fixes

* **web:** full role names and stable stack table widths; retake README screenshots ([#228](https://github.com/container-forest/container-forest/issues/228)) ([226f335](https://github.com/container-forest/container-forest/commit/226f335ea348d65e4c67ccafce718e01b10810c6))

## [0.23.1](https://github.com/container-forest/container-forest/compare/v0.23.0...v0.23.1) (2026-12-10)


### Bug Fixes

* **web:** colour JSON files in the Compose tab and name the stack directory ([#226](https://github.com/container-forest/container-forest/issues/226)) ([7bf5064](https://github.com/container-forest/container-forest/commit/7bf5064c1a550a9948660a7e8fd3252e194dbc00))

## [0.23.0](https://github.com/container-forest/container-forest/compare/v0.22.0...v0.23.0) (2026-12-10)


### Features

* Compose tab with the stack's files, changes and mounts ([#224](https://github.com/container-forest/container-forest/issues/224)) ([0fb04de](https://github.com/container-forest/container-forest/commit/0fb04de73c982e8c7ee9efe0d2c870416ee994ec))
* edit stack files in the Compose tab (ADR-0028) ([#225](https://github.com/container-forest/container-forest/issues/225)) ([d818b06](https://github.com/container-forest/container-forest/commit/d818b0634a663fd3615e72df62056e9a263bcb91))


### Bug Fixes

* **agent:** don't report the link a former secret file left before deploy ([#221](https://github.com/container-forest/container-forest/issues/221)) ([33db0e7](https://github.com/container-forest/container-forest/commit/33db0e7f73a826ce1b559eabf00b60ff366389f6))

## [0.22.0](https://github.com/container-forest/container-forest/compare/v0.21.1...v0.22.0) (2026-12-09)


### Features

* **agent:** pull and update system containers through a helper container ([#217](https://github.com/container-forest/container-forest/issues/217)) ([5ac2aa2](https://github.com/container-forest/container-forest/commit/5ac2aa20d1b27319036d566c874e573c88eb45de))
* **aggregator:** self-update runs carried out by the agents' helpers ([#218](https://github.com/container-forest/container-forest/issues/218)) ([99a1799](https://github.com/container-forest/container-forest/commit/99a1799cbf69f704fa73f109f6b66443e03c6f2f))
* **web:** self-update wizard in system settings ([#219](https://github.com/container-forest/container-forest/issues/219)) ([4b80d06](https://github.com/container-forest/container-forest/commit/4b80d06086dcc4a25d78d403a79fa09df948b784))

## [0.21.1](https://github.com/container-forest/container-forest/compare/v0.21.0...v0.21.1) (2026-12-09)


### Bug Fixes

* **web:** no sideways scrolling anywhere; unmanaged stack actions in a ⋯ menu ([#214](https://github.com/container-forest/container-forest/issues/214)) ([c3aad8d](https://github.com/container-forest/container-forest/commit/c3aad8db0eb183393ee40895dcdfd1fb39f127c5))

## [0.21.0](https://github.com/container-forest/container-forest/compare/v0.20.0...v0.21.0) (2026-12-09)


### Features

* **agent:** report completed Compose jobs in stack health ([cc5fcb9](https://github.com/container-forest/container-forest/commit/cc5fcb98d5deaeb4c28ed9392b370a4f32eccdbc))
* **agent:** report completed Compose jobs in stack health ([ec19edd](https://github.com/container-forest/container-forest/commit/ec19edd2f06bfe2567ad8f871fdb59c23e142b96))
* show who started deployments, users' roles and last sign-in, container details ([#213](https://github.com/container-forest/container-forest/issues/213)) ([581dead](https://github.com/container-forest/container-forest/commit/581deadaadc8e5cf2cef06ae9ad110743c495083))
* **web:** audit log as in the redesign ([c49c72e](https://github.com/container-forest/container-forest/commit/c49c72ee31c3ba623e1f1460785d501152a4efea))
* **web:** breadcrumbs, status colours, sidebar and stack overview as in the redesign ([e5568d4](https://github.com/container-forest/container-forest/commit/e5568d4751504e3f6335104c8c9ff76314308c72))
* **web:** container page header and log toolbar as in the redesign ([b66968c](https://github.com/container-forest/container-forest/commit/b66968c5e2745aa5524a18e1f41f9a14de3a8614))
* **web:** containers list as in the redesign ([ad305d1](https://github.com/container-forest/container-forest/commit/ad305d1339ac210cd8a18f7d1f89b9131a6f0139))
* **web:** deployment page as in the redesign ([cf6c921](https://github.com/container-forest/container-forest/commit/cf6c9213eeebb14e44a9c55af7e8a1538ed11d43))
* **web:** environment page as in the redesign ([acd5042](https://github.com/container-forest/container-forest/commit/acd5042a92b6148b6724e2c8cab066f4671cec19))
* **web:** environments list as in the redesign ([99e6dec](https://github.com/container-forest/container-forest/commit/99e6decb04f1697676dbb5af7a3df86213fa2c8a))
* **web:** finish the panel redesign ([80c2dbc](https://github.com/container-forest/container-forest/commit/80c2dbcfc285cceca1a6a48a53c978570b1a3c1f))
* **web:** home page as in the redesign ([8e8a40c](https://github.com/container-forest/container-forest/commit/8e8a40c698f056df8e75f9a1cfa5eb6608903248))
* **web:** my account and system settings as in the redesign ([1add0ec](https://github.com/container-forest/container-forest/commit/1add0ecde2a0ce08cd4d1c3ca86808078f7f3def))
* **web:** notifications and SOPS keys as in the redesign ([4c9ace4](https://github.com/container-forest/container-forest/commit/4c9ace427e1b7d9a2c7527e707f0113c40432cce))
* **web:** phone layout as in the redesign ([ec91cc5](https://github.com/container-forest/container-forest/commit/ec91cc579f4ae131ee35a106599d54e105ec453c))
* **web:** repositories list as in the redesign ([1a7be51](https://github.com/container-forest/container-forest/commit/1a7be51934f40bbf33478dc7cd1651b5a465e2b8))
* **web:** search and jump dialog as in the redesign ([ab6d2ea](https://github.com/container-forest/container-forest/commit/ab6d2ea58fb101044e59ddca96f1d33b1db45538))
* **web:** stack deployments and automation tabs as in the redesign ([3e1bbb5](https://github.com/container-forest/container-forest/commit/3e1bbb545813605ef8736f18df07fd449074c4bc))
* **web:** stacks list as in the redesign ([1d0a3c6](https://github.com/container-forest/container-forest/commit/1d0a3c65e87790f9c5f273ecd2f90ae273ccce8d))
* **web:** unmanaged stack page as in the redesign ([64da1a2](https://github.com/container-forest/container-forest/commit/64da1a2a832175003d7428e80a3bc76cdabf4214))
* **web:** users list and user header as in the redesign ([d603f93](https://github.com/container-forest/container-forest/commit/d603f931532afa3228d0dcfdb2948fb15b2dd1ac))

## [0.20.0](https://github.com/container-forest/container-forest/compare/v0.19.0...v0.20.0) (2026-12-08)


### Features

* **aggregator:** environment slugs and per-stack deployment numbers ([9ba45c2](https://github.com/container-forest/container-forest/commit/9ba45c20c1ff7cfc67cceabd3ece9390822a5055))
* commit subjects, branch status and the aggregator version ([babdf33](https://github.com/container-forest/container-forest/commit/babdf33d46f100d68f5572ab366f9b6ef5a66126))
* **web:** add sidebar pins, a user menu, and an icon rail ([b9ae068](https://github.com/container-forest/container-forest/commit/b9ae068884db8997d2a4120b07f4d201280f9b69))
* **web:** add system settings and user tabs ([df4c06c](https://github.com/container-forest/container-forest/commit/df4c06c2329edbc078ebc66a5788e095ba769ae4))
* **web:** complete the container-forest panel redesign ([127bc0d](https://github.com/container-forest/container-forest/commit/127bc0d2280d16219170cded3f041bea2e88f91e))
* **web:** confirm container actions opened from search ([0a84dc6](https://github.com/container-forest/container-forest/commit/0a84dc65f74581b71a6fc9afd9186072c0ae79ad))
* **web:** containers grouped by stack with problem chips and current usage ([5ac157d](https://github.com/container-forest/container-forest/commit/5ac157d5e1c28d754e5056a8d8b3e59805f16470))
* **web:** Ctrl K jump dialog ([e0c2b4b](https://github.com/container-forest/container-forest/commit/e0c2b4bbd3c34dfa776285ec28d5f54d29ba334c))
* **web:** environment and container pages with a header and tabs ([ad0dc0f](https://github.com/container-forest/container-forest/commit/ad0dc0fa370308e7cf3d22820ff1bbb982ab01c0))
* **web:** environment pages under /env/&lt;slug&gt;/ with names and deployment numbers ([8808807](https://github.com/container-forest/container-forest/commit/88088076c2b0129081b9c26301a1c81b36dd3535))
* **web:** environments as a fleet table ([c76e159](https://github.com/container-forest/container-forest/commit/c76e15993f0d44563370397d0b791734120bc3a9))
* **web:** group related account and administration pages ([9f1715a](https://github.com/container-forest/container-forest/commit/9f1715a4742cbd74bb8edc035bf9547464595510))
* **web:** home page across environments with type-to-search ([96b6b17](https://github.com/container-forest/container-forest/commit/96b6b172eea2fef398337b483e5430c34d9cfa29))
* **web:** keys tabs with key usage, deployment facts beside the log ([a662f01](https://github.com/container-forest/container-forest/commit/a662f01d6042d1432e7a17dc39aa0b77c6d0b4ab))
* **web:** merge my settings, repositories with connections, and the audit log with open terminals ([28adb50](https://github.com/container-forest/container-forest/commit/28adb5007ec59d39e6a4e68bafe104b043e40d6e))
* **web:** notification rules as one grid ([31a562b](https://github.com/container-forest/container-forest/commit/31a562b5d3ec3ed79ce7e18acfb01175ba5725e5))
* **web:** panel URLs by environment slug, names and deployment numbers ([9fc065b](https://github.com/container-forest/container-forest/commit/9fc065b6733637923982418d616ec432a8a9b3a7))
* **web:** present system and environment settings as rows ([111f06c](https://github.com/container-forest/container-forest/commit/111f06cc47a778a57cdaa7aed376479c0fd3fddc))
* **web:** show a copyable SOPS rule on the environment keys page ([14e733f](https://github.com/container-forest/container-forest/commit/14e733f2b1037048a8b5489c1e86fa2552d41aba))
* **web:** sidebar with a user menu, pinned stacks, folding administration and an icon rail ([20861f7](https://github.com/container-forest/container-forest/commit/20861f74635d279131bd4b43203750730bdfc3bc))
* **web:** stack page as a header with tabs ([c36d3ab](https://github.com/container-forest/container-forest/commit/c36d3abf9c28246e255fcd3c9ab081f169931701))
* **web:** stack page as a header with tabs ([b9a3f53](https://github.com/container-forest/container-forest/commit/b9a3f53cc926bbad5a21cb47bf392b1205fb325b))
* **web:** stack settings as rows ([27628da](https://github.com/container-forest/container-forest/commit/27628dac55d7760124c2059468354ad43783e105))
* **web:** stacks list with health, chips and rows that fold open to containers ([73a0e27](https://github.com/container-forest/container-forest/commit/73a0e27bd94cd80d8e688998fb10f08dd91ff35c))
* **web:** system settings page and user page tabs ([344f465](https://github.com/container-forest/container-forest/commit/344f46562df36740d0b6c8cabfa9522ad793c4fe))


### Bug Fixes

* **cli:** regenerate client for API version and commit details ([7ebae5f](https://github.com/container-forest/container-forest/commit/7ebae5f294af8982ea53d8f367dc75289353a9f1))
* **web:** render suggested pages without a query match ([22d33d8](https://github.com/container-forest/container-forest/commit/22d33d889b7fed7fa430c4fc195be05cf186da4b))

## [0.19.0](https://github.com/container-forest/container-forest/compare/v0.18.1...v0.19.0) (2026-12-07)


### Features

* **cli:** package the CLI as a Nix flake ([5de4414](https://github.com/container-forest/container-forest/commit/5de4414c469f5c77b4bec54078e55db10f410cb9))
* **cli:** package the CLI as a Nix flake ([c61b442](https://github.com/container-forest/container-forest/commit/c61b442a1b9ac0c5d49fd6e6c15c438aea9d27f8))


### Bug Fixes

* **aggregator:** don't exempt a data directory that reaches a protected path ([aad6a23](https://github.com/container-forest/container-forest/commit/aad6a23e11ff3bcd790b4852a89eb1bb33081eaf))
* **aggregator:** keep an agent online while its link moves to a new session ([dc3ebb9](https://github.com/container-forest/container-forest/commit/dc3ebb904d2183813fad1d179a776b657257be6f))
* **aggregator:** keep an agent online while its link moves to a new session ([2854084](https://github.com/container-forest/container-forest/commit/285408437e485141574026c2a4443b6f69cba5cf))
* **cli:** link Swift and ICU for the Nix build on macOS ([8824d54](https://github.com/container-forest/container-forest/commit/8824d5409c3917d5393b4d4ee7f039ec49929040))
* **cli:** put clang on PATH for the Nix build on macOS ([c218634](https://github.com/container-forest/container-forest/commit/c218634fa8825352226725c7d09bd24b5afdaaae))
* **web,aggregator:** label allowances by risk, protect data directories that reach host paths ([b1ddc84](https://github.com/container-forest/container-forest/commit/b1ddc84e3b58381cfd53f3c89c3dd726c4fbaf9f))
* **web,aggregator:** label allowances by what they really risk ([200581e](https://github.com/container-forest/container-forest/commit/200581eda00290849c22f360fed478a8656376a6))

## [0.18.1](https://github.com/container-forest/container-forest/compare/v0.18.0...v0.18.1) (2026-12-07)


### Bug Fixes

* **agent,aggregator:** keep a link's requests through a stalled session's reset ([d89b8df](https://github.com/container-forest/container-forest/commit/d89b8dfd87e27bd4f37e9ec3e9db760f0544ce0d))
* **agent,aggregator:** keep a link's requests through a stalled session's reset ([6e0607f](https://github.com/container-forest/container-forest/commit/6e0607f940907a3b3a51d91bcd603c0ec527c9a2))

## [0.18.0](https://github.com/container-forest/container-forest/compare/v0.17.0...v0.18.0) (2026-12-06)


### Features

* **cli:** get through Cloudflare Access in front of the aggregator ([518a74e](https://github.com/container-forest/container-forest/commit/518a74eac46441400558438a601848f09fd2a930))
* **cli:** get through Cloudflare Access in front of the aggregator ([a96ca15](https://github.com/container-forest/container-forest/commit/a96ca15800b8449f665b621d6b9653432cd178b9))

## [0.17.0](https://github.com/container-forest/container-forest/compare/v0.16.1...v0.17.0) (2026-12-06)


### ⚠ BREAKING CHANGES

* **cli:** recovery-key and repo reencrypt commands; secrets commands add registered recovery keys, --recovery removed (ADR-0024)

### Features

* **aggregator:** recovery keys, re-encrypting repositories and skipping unchanged deployments (ADR-0024) ([823b6f3](https://github.com/container-forest/container-forest/commit/823b6f3780a7da11d66ebe048e95826d0e7fa16d))
* **aggregator:** sign git servers' SSH key verification tokens with the aggregator's key ([5592a5c](https://github.com/container-forest/container-forest/commit/5592a5c57fc72521984b500350e446390f1a537d))
* **aggregator:** sign git servers' SSH key verification tokens with the aggregator's key ([4ba2e26](https://github.com/container-forest/container-forest/commit/4ba2e263043e89c96c70041a84bfe2d8b132a062))
* **cli:** recovery-key and repo reencrypt commands; secrets commands add registered recovery keys, --recovery removed (ADR-0024) ([153cafd](https://github.com/container-forest/container-forest/commit/153cafd5e08aadf0547fa3899aeeb54fc8532745))
* **web:** recovery keys and re-encrypting repositories on the keys page; unchanged deployments and new labels ([fb3d62f](https://github.com/container-forest/container-forest/commit/fb3d62f4a7a2413849500193dbea25d1a0f16767))


### Bug Fixes

* **agent:** acknowledge link messages and send again what a frozen session lost ([63f8377](https://github.com/container-forest/container-forest/commit/63f8377037c98dbbe4350dd3967b716e2ce95fe1))
* **agent:** acknowledge link messages and send again what a frozen session lost ([40fdf00](https://github.com/container-forest/container-forest/commit/40fdf008c43eb609919c651cbc271cc22985badc))

## [0.16.1](https://github.com/container-forest/container-forest/compare/v0.16.0...v0.16.1) (2026-12-05)


### Bug Fixes

* **agent:** retry at once after a failed connection on a capped link ([1aaa80c](https://github.com/container-forest/container-forest/commit/1aaa80c544682a12acabdf83cae0130c16c71ba0))
* **agent:** retry at once after a failed connection on a capped link ([3e5aef1](https://github.com/container-forest/container-forest/commit/3e5aef1fc6e393b9a0a116a60965f61b2b8aa0bb))

## [0.16.0](https://github.com/container-forest/container-forest/compare/v0.15.0...v0.16.0) (2026-12-05)


### Features

* **agent:** capped connections for networks that freeze a connection after a few KB ([8b27c79](https://github.com/container-forest/container-forest/commit/8b27c79957908e3616d3af6a1d38247ad8f3ff14))
* **agent:** capped connections for networks that freeze a connection after a few KB ([5c13eba](https://github.com/container-forest/container-forest/commit/5c13eba10af331ec5cf8b07cf8f7eb5e900ffc66))
* terminals on the link with capped connections ([e0242e3](https://github.com/container-forest/container-forest/commit/e0242e33308c1dad8b6d0fbfe463db64485063c5))
* terminals on the link with capped connections ([086f082](https://github.com/container-forest/container-forest/commit/086f082e23c5498794f85dc806bd020e3fd67d74))


### Bug Fixes

* **agent:** send resource usage with capped connections ([e761f54](https://github.com/container-forest/container-forest/commit/e761f5498ed5c7d399a7d53bee09d211ad4d3cdb))
* **agent:** send resource usage with capped connections ([a5a7db1](https://github.com/container-forest/container-forest/commit/a5a7db1707d851c4026b2e07307c282f793c207c))

## [0.15.0](https://github.com/container-forest/container-forest/compare/v0.14.1...v0.15.0) (2026-12-05)


### Features

* **agent:** quick connections and a proxy for the connection to the aggregator ([b4a31b7](https://github.com/container-forest/container-forest/commit/b4a31b78cb5753537ab5db6157dee66f07266377))
* **agent:** quick connections and a proxy for the connection to the aggregator ([3f229e1](https://github.com/container-forest/container-forest/commit/3f229e154c4232b612bfb12c91b64b630129edc3))

## [0.14.1](https://github.com/container-forest/container-forest/compare/v0.14.0...v0.14.1) (2026-12-04)


### Bug Fixes

* **web:** keep the sidebar in place at the bottom of the page ([fe1cc53](https://github.com/container-forest/container-forest/commit/fe1cc5374e8de3a2dcb0f1a6b597aa03f3ca8686))
* **web:** keep the sidebar in place at the bottom of the page ([3190746](https://github.com/container-forest/container-forest/commit/3190746e34c6dece78e311f5fa06467011a85858))

## [0.14.0](https://github.com/container-forest/container-forest/compare/v0.13.0...v0.14.0) (2026-12-03)


### Features

* attach to a container's main process ([f15f7ab](https://github.com/container-forest/container-forest/commit/f15f7ab69e5381b5fd71876efbbd4e1947a47c51))
* attach to a container's main process ([2f26c6d](https://github.com/container-forest/container-forest/commit/2f26c6dba6382516e756cf17837ec8aa6cd0e7ba))
* **cli:** forest container exec ([d310517](https://github.com/container-forest/container-forest/commit/d3105171ec33006f9f5e4016ab3d5337c670fe23))
* **cli:** forest container exec ([9e81dd5](https://github.com/container-forest/container-forest/commit/9e81dd5e7037878005cd8e2f5be05edbcac79179))
* container terminal in the panel ([47b9fe2](https://github.com/container-forest/container-forest/commit/47b9fe2eb71cfc5ff0d528aa46ac550fc296c21b))
* container terminal in the panel and the exec right in token forms ([3d948ce](https://github.com/container-forest/container-forest/commit/3d948ce759319c8cf040e96a55236d46d047a9d8))
* exec in containers over a WebSocket ([8862ee6](https://github.com/container-forest/container-forest/commit/8862ee646aeb1d4543bfafcbbbb8a304cd6c7ff5))
* exec in containers over a WebSocket (ADR-0022) ([982cc80](https://github.com/container-forest/container-forest/commit/982cc802f839a0aeafb0f9e83340575d0d1e6953))
* live container logs over server-sent events ([6001ff5](https://github.com/container-forest/container-forest/commit/6001ff5e624d018432285a8552ad70cf36b7de39))
* live container logs over server-sent events (ADR-0022) ([dac9aff](https://github.com/container-forest/container-forest/commit/dac9affa93ca250109f3a4a145fe40f80e615b4f))
* open terminals for administrators, agent exec support, idle warning, terminal search and links ([fb17c33](https://github.com/container-forest/container-forest/commit/fb17c333a1753cb784c4b5fbb901a3dc64902a54))
* open terminals for administrators, exec support from agents, idle warning ([ab76320](https://github.com/container-forest/container-forest/commit/ab763209cc529936486a0101ede96cd3a505b983))
* **web:** open terminals screen, idle warning, search and links in the terminal ([022f035](https://github.com/container-forest/container-forest/commit/022f035e306863c027f423f51eaf9445c57129ad))


### Bug Fixes

* **aggregator:** end terminal sessions with a close handshake ([39aea77](https://github.com/container-forest/container-forest/commit/39aea77877f6b7109955d588865bc0f8a1678923))
* line ends of a process without a TTY in terminals ([b455b34](https://github.com/container-forest/container-forest/commit/b455b342d9f03abd592dd6915a698d35519bc651))
* **web:** clearer user field in the terminal form ([2d43166](https://github.com/container-forest/container-forest/commit/2d43166fda6b4efa8eeae793e4d7f39a2f0b0f08))
* **web:** keep optional packages in the lock file ([2c1125e](https://github.com/container-forest/container-forest/commit/2c1125ebfd98f59e8c22a25c459b708ced05d974))
* **web:** proxy terminal WebSockets in the dev server ([80c6997](https://github.com/container-forest/container-forest/commit/80c69970ae81bf87c4a01b80617561332fc7df19))

## [0.13.0](https://github.com/container-forest/container-forest/compare/v0.12.1...v0.13.0) (2026-11-30)


### ⚠ BREAKING CHANGES

* **cli:** forest secrets add, remove, adopt, updatekeys, fix-eol and rule list|add|remove are now protect, unprotect, init, sync --all, sync and access list|set|remove. The old names stay as hidden aliases with a note for one minor release.

### Features

* **api:** repositoryUrl on the stack response (ADR-0021) ([aa9a1c6](https://github.com/container-forest/container-forest/commit/aa9a1c6b7f47afd58f609c936f4db377127bbae0))
* **cli:** rework forest secrets commands (ADR-0021) ([7c24286](https://github.com/container-forest/container-forest/commit/7c24286cfc8e7e653ae2bc0e2bcaeced241afb1b))
* **cli:** secrets check catches a secret file taken out of the filter by hand; sync skips files without a rule ([430e172](https://github.com/container-forest/container-forest/commit/430e17219ce3fd392bda65d62a749040ad0bdc64))
* reveal, download and edit a stack's secrets in the panel (ADR-0020) ([070a5b0](https://github.com/container-forest/container-forest/commit/070a5b0f4d2e0c17a6fc701572621e7e7fb1383d))
* secrets in the panel (ADR-0020) ([ac6d4ab](https://github.com/container-forest/container-forest/commit/ac6d4ab062e9fb81109d82b620cfebe7cb083e00))


### Bug Fixes

* mask and edit binary-format sops files in the panel ([9af04c5](https://github.com/container-forest/container-forest/commit/9af04c5fdfec4f32bd71e0163ad6f188e80732e7))
* mask and edit binary-format sops files in the panel ([3c2976b](https://github.com/container-forest/container-forest/commit/3c2976bf500cff29d57eb23bef4fe14494eef59d))
* **web:** mask encrypted values in the secret edit review ([724cb29](https://github.com/container-forest/container-forest/commit/724cb29f4e0918bde3d07e78c705581f051116bd))

## [0.12.1](https://github.com/container-forest/container-forest/compare/v0.12.0...v0.12.1) (2026-11-28)


### Bug Fixes

* **web:** keep stderr labels inside the log box so the page doesn't scroll past the layout ([ef0e498](https://github.com/container-forest/container-forest/commit/ef0e498627cda951ce6ca6762aeca53a18fb0172))
* **web:** keep stderr labels inside the log box so the page doesn't scroll past the layout ([f341a29](https://github.com/container-forest/container-forest/commit/f341a290f7faaecd7e07a41812be47ff3ddeefc1))

## [0.12.0](https://github.com/container-forest/container-forest/compare/v0.11.1...v0.12.0) (2026-11-24)


### Features

* optionally require two-factor authentication for all users ([c0685e8](https://github.com/container-forest/container-forest/commit/c0685e897cc3fdcbbb37bdda3137b1a9f487e99b))
* optionally require two-factor authentication for all users ([396b316](https://github.com/container-forest/container-forest/commit/396b316d6b70710a03f376e7538d8deef43404b5))

## [0.11.1](https://github.com/container-forest/container-forest/compare/v0.11.0...v0.11.1) (2026-11-24)


### Bug Fixes

* **deploy:** publish images as ghcr.io/container-forest/&lt;name&gt; ([92975cf](https://github.com/container-forest/container-forest/commit/92975cf8db1bd45e0cb5e95b203912681486498b))
* **deploy:** publish images as ghcr.io/container-forest/&lt;name&gt; ([d169542](https://github.com/container-forest/container-forest/commit/d169542260efc858400c6b31abbf21cfde49380e))

## [0.11.0](https://github.com/container-forest/container-forest/compare/v0.10.1...v0.11.0) (2026-11-24)


### Features

* require the code with an administrator's password, Discord optional ([ee0a8a5](https://github.com/container-forest/container-forest/commit/ee0a8a57764b800e9915b08623b6bac970969909))
* roll back a stack to a commit it deployed before ([e07486e](https://github.com/container-forest/container-forest/commit/e07486e25555d09df47504bfd0052ee7161ca994))
* roll back a stack to a commit it deployed before ([857ee38](https://github.com/container-forest/container-forest/commit/857ee3821a5e4ca1c9831099cb9a95593b79f44e))
* two-factor authentication with an authenticator app ([c2547da](https://github.com/container-forest/container-forest/commit/c2547dabd291dfbbd29817704444df3e10bac10c))
* two-factor authentication with an authenticator app ([4d42a73](https://github.com/container-forest/container-forest/commit/4d42a738b786485f04f30d08dfcef3b1e7b0f472))

## [0.10.1](https://github.com/lepterion/container-forest/compare/v0.10.0...v0.10.1) (2026-11-23)


### Bug Fixes

* **web:** keep byte axis labels below 1000 of a unit ([a0d3d4b](https://github.com/lepterion/container-forest/commit/a0d3d4b761b6dae34381cce668d33cb57f56cc62))
* **web:** keep byte axis labels below 1000 of a unit ([6544296](https://github.com/lepterion/container-forest/commit/6544296c8b926d4609aeb5c4cae50f29212981e2))

## [0.10.0](https://github.com/lepterion/container-forest/compare/v0.9.0...v0.10.0) (2026-11-16)


### Features

* **agent:** collect container and host resource usage ([95cc15d](https://github.com/lepterion/container-forest/commit/95cc15dbe6865c3f3d8e42642b445d375f558a28))
* **aggregator:** notify about high resource usage ([083856e](https://github.com/lepterion/container-forest/commit/083856e173313345e7f7dcf87f1f2b34a014d65d))
* **aggregator:** store resource usage and serve it to the panel ([1bdc9d2](https://github.com/lepterion/container-forest/commit/1bdc9d29d1eab2261f96e5bd6e7b9f9782a21ae1))
* **bot:** /stats shows an environment's host and busiest containers ([8b1a815](https://github.com/lepterion/container-forest/commit/8b1a8154995ef17629114e3ccb1096e97fac65ae))
* **cli:** show resource usage with forest container stats and env stats ([d6be532](https://github.com/lepterion/container-forest/commit/d6be5329c1e0204ec9abf98999a27a0e7e2ef213))
* resource usage metrics for containers, stacks and hosts ([81ce7d4](https://github.com/lepterion/container-forest/commit/81ce7d43d339931c727979c7f2f4cfe22fab337e))
* **web:** back links return to the page a detail page was opened from ([b2c8da5](https://github.com/lepterion/container-forest/commit/b2c8da53e3bbade3ed208926f1a6b93c14c61a1c))
* **web:** make English the default panel language ([2dd12bd](https://github.com/lepterion/container-forest/commit/2dd12bdd313f3f959c6046d188a2bbc56f111f26))
* **web:** make English the default panel language ([01c15bd](https://github.com/lepterion/container-forest/commit/01c15bdd1077385fe87addd94c3edea54db2422f))
* **web:** resource usage graphs for containers, stacks and environments ([957bb9c](https://github.com/lepterion/container-forest/commit/957bb9c3240b9113ddfc0b0dd21622889e57fac4))
* **web:** resource usage graphs on unmanaged stack pages ([1051571](https://github.com/lepterion/container-forest/commit/1051571d02daba790628eaa328b5ee2299bc1c59))


### Bug Fixes

* **web:** byte axes step in round binary units ([ef80bf4](https://github.com/lepterion/container-forest/commit/ef80bf4e4e716a2ada3f73dd3d5222b56b36b7b6))
* **web:** container metrics subtitle and value axes ([4feb1fe](https://github.com/lepterion/container-forest/commit/4feb1fe68eafcbb0aebce665ce75c71c24dd180c))
* **web:** override minimatch under ts-morph to 11.0.8 ([5f94526](https://github.com/lepterion/container-forest/commit/5f9452621e4c71c47b5532b98532ad41dad85043))

## [0.9.0](https://github.com/lepterion/container-forest/compare/v0.8.0...v0.9.0) (2026-11-13)


### Features

* **web:** filter the stacks list by type, state and text ([bfdfac9](https://github.com/lepterion/container-forest/commit/bfdfac92fdb607e189d8a218f837bacb96aebd43))
* **web:** give unmanaged stacks a page of their own ([5ef3abf](https://github.com/lepterion/container-forest/commit/5ef3abf7417e96bbb5aae875c7da9e80d39084d3))


### Bug Fixes

* **web:** drop the compose command from unmanaged stack action labels ([ad04f37](https://github.com/lepterion/container-forest/commit/ad04f3728ebdb7b55ddf30378784e1e56ba30a77))
* **web:** keep the URL in step when an extension patches the History API ([c93dfe5](https://github.com/lepterion/container-forest/commit/c93dfe54eb6a72e9c25d0823b2ab26d501f882d2))

## [0.8.0](https://github.com/lepterion/container-forest/compare/v0.7.0...v0.8.0) (2026-11-13)


### Features

* **agent:** find and run unmanaged compose stacks, remove containers ([82df4d8](https://github.com/lepterion/container-forest/commit/82df4d836b3ebc9840831e43a378099bef187f33))
* **aggregator:** unmanaged stack operations and container removal ([d70b0ec](https://github.com/lepterion/container-forest/commit/d70b0ecaf68a1d7bf054206206a5d9b6e07e6309))
* **bot:** /stack-up, /stack-pull and /remove; unmanaged stacks in /stacks ([273cf40](https://github.com/lepterion/container-forest/commit/273cf402a00e50f7ef6c0a299e9ae77d57a7b7af))
* **cli:** forest unmanaged and forest container remove ([330471f](https://github.com/lepterion/container-forest/commit/330471f594a1a63813865b7e46ec29dfcac0ce26))
* **contracts:** add unmanaged stacks and container removal ([e03e73c](https://github.com/lepterion/container-forest/commit/e03e73cab86939185c2cb314fbda3816cbe8ea42))
* **web:** unmanaged stacks section and container removal ([d863c8a](https://github.com/lepterion/container-forest/commit/d863c8acae45d833f89ac158994f8662118aef86))
