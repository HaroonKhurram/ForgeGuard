# Task D8 — Empirical DSA Benchmark Methodology & Observed Results

## Repeatable Methodology
1. **JIT Warm-Up:** Every algorithm runs an unmeasured warm-up pass before timing to avoid .NET 10 Tiered JIT compilation skew.
2. **Input Sizes & Repetitions:**
   - **Range Queries:** $N \in \{1{,}000;\ 5{,}000;\ 10{,}000;\ 50{,}000;\ 100{,}000\}$, 500 random `[L, R]` queries (`Max`, `Min`, `Sum`), 5 repetitions per size (`seed = 42`).
   - **Sorting:** $N \in \{100;\ 500;\ 1{,}000;\ 2{,}500;\ 5{,}000\}$ across **Random** and **NearlySorted** (5% adjacent swaps simulating late-arriving sensor readings), 3 repetitions per configuration.
3. **Artifacts:** Raw CSVs (`d8_range_queries.csv`, `d8_sorting.csv`) and PNG charts (`d8_segment_tree_vs_linear_scan.png`, `d8_sorting_comparison.png`) are stored in `docs/benchmarks/`.

## Observed Results Explanation
- **Segment Tree vs. $O(n)$ Linear Scan:** Linear scan latency scales linearly with $N$, whereas `SegmentTree` query latency grows logarithmically ($O(\log n)$), delivering over an order-of-magnitude speedup at $N = 100{,}000$ after a one-time $O(n)$ `Build`.
- **Sorting Algorithms:** `QuickSort` (median-of-three pivot) and `MergeSort` scale as $O(n \log n)$ on random arrays, outperforming quadratic $O(n^2)$ `BubbleSort` and `SelectionSort`. On `NearlySorted` streams, `InsertionSort` approaches $O(n)$ behavior because few shifts occur—justifying its use in Task D6 for reordering late-arriving telemetry.
