#!/bin/bash
# Lab 9: print each mock-llm pod's name and its request counter, one pod per line.
# The counter comes from the mock server's own /metrics, read by a one-line Python inside each container.
for p in $(kubectl get pods -l app=mock-llm -o name); do
  n=$(kubectl exec "$p" -- python -c "import urllib.request as u; print(u.urlopen('http://127.0.0.1:8000/metrics').read().decode())" \
      | awk '/^mock_requests_total/ { print $2 }')
  echo "${p#pod/} ${n:-0}"
done
