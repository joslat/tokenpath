# Contributing to Tokenpath

Ideas, bug reports and pull requests are welcome. The [roadmap](docs/roadmap.md) lists what could come next; items
marked **good first contribution** need no deep knowledge of the code.

## Build and test

You need the .NET 10 SDK and Python 3.12. The labs themselves also need WSL 2 (Ubuntu 24.04) and, for Labs 2–5, an
NVIDIA GPU, but building and testing the app doesn't.

```powershell
dotnet build
dotnet test
python tools/ci/check_content.py
```

The tests that need WSL, a GPU or a running server skip themselves. To run the end-to-end one for AIPerf's dashboard,
set `TOKENPATH_WSL_TESTS=1`.

## Changing a lab

Labs 2–9 are generated: `tools/labgen/make_labN.py` writes `content/labs/labN.json`. Edit the generator, run it
(`python tools/labgen/make_lab3.py`; Lab 2's takes the output path), and commit both. `check_content.py` fails if a
lab's JSON doesn't match its generator.

Every word of a command shown in a lab has an explanation on hover: an annotation on the step, or an entry in
`content/glossary.json`. `chipcheck.py` lists the ones that are missing.

## Writing

The labs teach by predicting, measuring and explaining the gap. Keep text short and plain, explain a term where it
first appears, and say what a number means rather than only what it is.

## CI

`.github/workflows/ci.yml` builds, runs the tests and the content checks on Windows. To save Actions minutes, it runs
only for a pull request into `main` that touches code or content, or when started by hand from the Actions tab. Pushes
to a branch start nothing.

## Licence

Contributions are under the [Apache License 2.0](LICENSE), like the rest of the project (its section 5).
