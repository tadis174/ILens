# Noto Sans and Noto Sans Mono

The two documentation pages, `Build/doc/guide.html` and `Build/doc/reference.html`,
hold both fonts as base64, Latin letters only, so that they load nothing from the
web. The fonts are no part of `ILens.exe`.

- Copyright: 2022 The Noto Project Authors, https://github.com/notofonts/latin-greek-cyrillic
- Source URL: https://raw.githubusercontent.com/google/fonts/c92b209a838649c205a1565b5f28c1973e049659/ofl/notosans/OFL.txt
- Source URL: https://raw.githubusercontent.com/google/fonts/861dfa7816459ce00a07c9934af792d3a0ecbc1d/ofl/notosansmono/OFL.txt
- License: SIL Open Font License 1.1, vendored as `noto-fonts-LICENSE`. The license
  asks that its text goes along with the fonts, so it also stands in the comment above
  them in each page. No reserved font name is declared.
- Files embedded, as Google Fonts served them on 2026-12-24:
  - Noto Sans, latin, v42, 35,820 bytes,
    SHA-256 `51ca196f49a33e79e7870ff88ebd2829a3f627a51e7d690986618f0e7ad2b52d`
  - Noto Sans Mono, latin, v37, 32,108 bytes,
    SHA-256 `71f6c22d5dd256eaa9e48347bda6ac2c65f58980dd372ed5780fbdaca1186331`

## Refresh

When a page takes a newer version of a font, update the version, the size and the hash
above, and take `noto-fonts-LICENSE` and the two source URLs from the commit that last
changed each font's `OFL.txt` in https://github.com/google/fonts. `check.ps1` compares
the license text with both. It does not watch the fonts themselves, since no NuGet
package brings them.
