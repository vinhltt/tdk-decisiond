# Word list for generated passphrases

`eff-large-wordlist.txt` is an unchanged copy of the "long" word list of the Electronic Frontier Foundation (EFF): 7,776
words, one for every roll of five dice.

- Source: <https://www.eff.org/files/2016/07/18/eff_large_wordlist.txt>, downloaded on 2026-12-17
- SHA-256: `addd35536511597a02fa0a9ff1e5284677b8883b83e986e43f15a3db996b903e`
- Article: "EFF's New Wordlists for Random Passphrases", Joseph Bonneau, 2016-07-19,
  <https://www.eff.org/deeplinks/2016/07/new-wordlists-random-passphrases>
- License: Creative Commons Attribution 4.0 International (CC BY 4.0), <https://creativecommons.org/licenses/by/4.0/>, as
  stated at <https://www.eff.org/copyright>

The list is embedded in `tdkd-broker`, so every release has to carry this attribution next to its other third-party
notices. `eng/ci/third-party-licenses.sh` takes it from `eng/licenses/eff-large-wordlist.txt`.
