# Setup

Is your PC ready? Every check runs for real: in Windows, inside Ubuntu and online.

<img src="img/setup.png" width="900" alt="The Setup page">

1. **Verdict:** ready or not, and how many checks need a look.
   - **Check again** runs the local checks (under a minute).
   - **Run all checks, online too** also tests your keys against the endpoints.
2. **A group of checks:** each row says what it found, and how to fix it when it isn't green.
3. **Your keys:** length and prefix only. Values never appear.
4. **Your GPU:** the card in this PC, as Setup found it, or picked by hand when Setup got it wrong. Labs 2, 11 and 12 take
   its memory bandwidth from it, and Labs 2 and 5 its bus width. A card that isn't in `content/gpus/` shows as
   unknown: type its values into the labs, or add its file.

| Row | Means |
|---|---|
| ✓ green | fine |
| ⚠ amber | works, but worth a look (Ubuntu's slow start, for one, comes with its fix) |
| ⓘ blue | for information |
| ✕ red | blocks a lab |

[← Start here](start-here.md) · [Labs →](labs.md)
