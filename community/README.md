# Community results, card by card

Three labs measure your GPU the same way on every card, so their numbers can be put side by side. Each has a table
here, filled from the results people send.

## Lab 2: decode floors

Lab 2 measures how fast your GPU decodes: the time per token of two models of different size, a line through them,
and a sweep of users. The line's intercept is the fixed cost per token (kernel launches, sampling, scheduling); one
over its slope is the bandwidth your card really delivers.

<!-- results:start -->
| Card | Memory | Spec bandwidth | Fixed cost per token | Effective bandwidth | ITL, smallest model | Peak throughput | Driver · engine | Date |
|---|---|---|---|---|---|---|---|---|
| *No results yet: be the first.* | | | | | | | | |
<!-- results:end -->

## Lab 3: prefix caching

Lab 3 measures what the prefix cache buys: the time to the first token with and without it, on prompts that share a
long beginning, and how much still comes from the cache once more prefixes compete for the KV cache than fit in it.

<!-- lab3:start -->
| Card | Memory | Model | KV cache (tokens) | TTFT speed-up | From the cache, one prefix | From the cache, many prefixes | Throughput, cache versus none | Settings | Driver · engine | Date |
|---|---|---|---|---|---|---|---|---|---|---|
| *No results yet: be the first.* | | | | | | | | | | |
<!-- lab3:end -->

## Lab 5: serving curves

Lab 5 sweeps users against vLLM: the time per token at one user, the peak throughput, and the knee, the most users
whose first token still arrives inside the target.

<!-- lab5:start -->
| Card | Memory | Model | KV cache (tokens) | ITL p50 at 1 user (ms) | Bandwidth floor (ms) | Knee (users) | Peak throughput (tok/s) | Settings | Driver · engine | Date |
|---|---|---|---|---|---|---|---|---|---|---|
| *No results yet: be the first.* | | | | | | | | | | |
<!-- lab5:end -->

## Add yours

1. Run the lab's steps:
   - Lab 2: at least steps 5 and 8 (the two BF16 models), and step 6 for the sweep.
   - Lab 3: all six steps.
   - Lab 5: station 6's check and vLLM server, then station 8's sweep. Station 1 adds the bandwidth floor. A sweep
     against NIM doesn't count: NIM's profiles differ by GPU.
2. Open the lab's **Report** tab. Under **Share your card's result**, press **Save for a pull request**. That writes
   `community/results/<card>-<date>.json` for Lab 2, or `community/results/<lab>/<card>-<model>-<date>.json` for the others,
   in your clone.
3. Run `python tools/community/make_table.py` to add it to its table above.
4. Commit both files on a branch and open a pull request.

The file holds the card's name and memory, the driver, the vLLM version, the model, the lab's settings, the date and
the measured numbers. No names, paths or keys. A pull request with a result is checked by
`python tools/community/make_table.py --check`.

Numbers from different drivers, vLLM versions or Windows versions aren't strictly comparable: the table keeps them,
so differences can be seen.
