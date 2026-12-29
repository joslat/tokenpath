# Community results: decode floors, card by card

Lab 2 measures how fast your GPU decodes, the same way on every card: the time per token of two models of different
size, a line through them, and a sweep of users. The line's intercept is the fixed cost per token (kernel launches,
sampling, scheduling); one over its slope is the bandwidth your card really delivers. This table collects those
numbers from everyone who ran it.

<!-- results:start -->
| Card | Memory | Spec bandwidth | Fixed cost per token | Effective bandwidth | ITL, smallest model | Peak throughput | Driver · engine | Date |
|---|---|---|---|---|---|---|---|---|
| *No results yet: be the first.* | | | | | | | | |
<!-- results:end -->

## Add yours

1. Run Lab 2: at least steps 5 and 8 (the two BF16 models), and step 6 for the sweep.
2. Open the lab's **Report** tab. Under **Share your card's result**, press **Save for a pull request**. That writes
   `community/results/<card>-<date>.json` in your clone.
3. Run `python tools/community/make_table.py` to add it to the table above.
4. Commit both files on a branch and open a pull request.

The file holds the card's name and memory, the driver, the vLLM version, the date and the measured numbers. No names,
paths or keys. A pull request with a result is checked by `python tools/community/make_table.py --check`.

Numbers from different drivers, vLLM versions or Windows versions aren't strictly comparable: the table keeps them,
so differences can be seen.
