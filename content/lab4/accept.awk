# vLLM's counters before a run (first file) and after it (second file): what was generated, drafted and accepted in between.
# Each line is "metric{labels} value"; the counters only grow, so after minus before is this run's share (warm-up included).
# FILENAME, not NR == FNR: the first file can be empty, and then NR == FNR would hold for the second file too.
FILENAME == ARGV[1] { before[$1] = $NF; next }
{ delta = $NF - before[$1] }
/^vllm:generation_tokens_total/ { generated += delta }
/^vllm:spec_decode_num_drafts_total/ { drafts += delta }
/^vllm:spec_decode_num_draft_tokens_total/ { drafted += delta }
/^vllm:spec_decode_num_accepted_tokens_total/ { accepted += delta }
/^vllm:spec_decode_num_accepted_tokens_per_pos_total/ {
  match($1, /position="[0-9]+"/); p = substr($1, RSTART + 10, RLENGTH - 11) + 0
  pos[p] += delta; if (p + 1 > npos) npos = p + 1
}
END {
  if (drafts == 0) { print "speculation: off (no drafts during this run)"; exit }
  printf "speculation: %d of %d drafted tokens accepted (%.1f%%), %.2f tokens per step when it drafts\n", accepted, drafted, 100 * accepted / drafted, 1 + accepted / drafts
  for (i = 0; i < npos; i++) printf "draft token %d accepted in %.0f%% of drafting steps\n", i + 1, 100 * pos[i] / drafts
  # Every step emits one token of the model's own plus the drafts it accepted, so steps = generated - accepted.
  if (generated > accepted) {
    steps = generated - accepted
    printf "drafted on %.0f%% of steps; over all steps: %.2f tokens per step\n", 100 * drafts / steps, generated / steps
  }
}
