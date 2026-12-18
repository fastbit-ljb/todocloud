"""Reproducible latency & code-size benchmark for TodoCloud Hybrid RAG.

Measures:
1. Source line count & non-empty/non-comment code lines of server/app/rag.py
2. Index build time + per-query average/p95 latency on:
   - Standard eval corpus (36 records -> 41 chunks, 30 queries x 20 rounds = 600 searches)
   - Realistic heavy-user corpus (360 records -> ~410 chunks, 30 queries x 10 rounds = 300 searches)
3. End-to-end 30-query 5-config ablation accuracy invariants (ensuring zero accuracy regression).
"""
from __future__ import annotations

import json
import statistics
import sys
import time
from pathlib import Path

SERVER_DIR = Path(__file__).resolve().parents[1]
if str(SERVER_DIR) not in sys.path:
    sys.path.insert(0, str(SERVER_DIR))

from app.rag import HybridRetriever, build_user_chunks  # noqa: E402
from eval.rag_eval import DATASET_PATH, run_benchmark  # noqa: E402


RAG_FILE = SERVER_DIR / "app" / "rag.py"


def count_lines(path: Path) -> dict[str, int]:
    raw_lines = path.read_text(encoding="utf-8").splitlines()
    code_lines = [
        line for line in raw_lines
        if line.strip() and not line.strip().startswith("#")
    ]
    return {
        "total_lines": len(raw_lines),
        "code_lines": len(code_lines),
        "bytes": path.stat().st_size,
    }


def expand_corpus(corpus: dict, factor: int) -> tuple[list[dict], list[dict], list[dict]]:
    tasks, ideas, convs = [], [], []
    for rep in range(factor):
        suffix = f" (归档批次 {rep})" if rep > 0 else ""
        for t in corpus["tasks"]:
            nt = dict(t)
            nt["id"] = int(t["id"]) + rep * 1000
            nt["title"] = t["title"] + suffix
            tasks.append(nt)
        for idea in corpus["ideas"]:
            ni = dict(idea)
            ni["id"] = int(idea["id"]) + rep * 1000
            ni["content"] = idea["content"] + suffix
            ideas.append(ni)
        for c in corpus["conversations"]:
            nc = dict(c)
            nc["id"] = f"{c['id']}-r{rep}" if rep > 0 else c["id"]
            nc["title"] = c["title"] + suffix
            convs.append(nc)
    return tasks, ideas, convs


def bench_scale(dataset: dict, factor: int, build_rounds: int, query_rounds: int) -> dict:
    tasks, ideas, convs = expand_corpus(dataset["corpus"], factor)
    queries = [q["query"] for q in dataset["queries"]]

    # Measure index build (chunking + BM25 + dense vector indexing)
    build_times_ms: list[float] = []
    retriever = None
    chunks = []
    for _ in range(build_rounds):
        t0 = time.perf_counter()
        chunks = build_user_chunks(tasks, ideas, convs)
        retriever = HybridRetriever(chunks)
        build_times_ms.append((time.perf_counter() - t0) * 1000.0)

    assert retriever is not None
    # Warmup 1 pass
    for q in queries[:5]:
        retriever.search(q, top_k=3, mode="hybrid_rerank")

    query_times_ms: list[float] = []
    for _ in range(query_rounds):
        for q in queries:
            t0 = time.perf_counter()
            retriever.search(q, top_k=3, mode="hybrid_rerank")
            query_times_ms.append((time.perf_counter() - t0) * 1000.0)

    query_times_ms.sort()
    p95_idx = min(len(query_times_ms) - 1, int(len(query_times_ms) * 0.95))
    return {
        "records": len(tasks) + len(ideas) + len(convs),
        "chunks": len(chunks),
        "build_avg_ms": round(statistics.mean(build_times_ms), 3),
        "query_avg_ms": round(statistics.mean(query_times_ms), 3),
        "query_p95_ms": round(query_times_ms[p95_idx], 3),
        "total_queries_measured": len(query_times_ms),
    }


def run_perf() -> dict:
    dataset = json.loads(DATASET_PATH.read_text(encoding="utf-8"))
    size = count_lines(RAG_FILE)
    std = bench_scale(dataset, factor=1, build_rounds=15, query_rounds=20)
    heavy = bench_scale(dataset, factor=10, build_rounds=5, query_rounds=10)
    eval_report = run_benchmark()
    tuned = next(
        row for row in eval_report["retrieval_ablations"]
        if row["name"] == "Hybrid+Rerank+Gate (Tuned 240/50)"
    )
    return {
        "code_size": size,
        "standard_36_records": std,
        "heavy_360_records": heavy,
        "accuracy_guard": {
            "recall_at_1": tuned["recall_at_1"],
            "recall_at_3": tuned["recall_at_3"],
            "mrr_at_3": tuned["mrr_at_3"],
            "hard_negative_p1": tuned["counts"]["hard_negative_p1"],
            "top1_fact_completeness": tuned["counts"]["top1_fact_completeness"],
            "abstention": tuned["counts"]["abstention"],
            "false_abstention_rate": tuned["false_abstention_rate"],
            "injection_isolation": tuned["counts"]["injection_isolation"],
            "grounding_verifier": f"{eval_report['grounding_verifier']['passed']}/{eval_report['grounding_verifier']['total']}",
        },
    }


if __name__ == "__main__":
    print(json.dumps(run_perf(), ensure_ascii=False, indent=2))
