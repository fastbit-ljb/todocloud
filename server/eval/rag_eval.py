"""Reproducible RAG evaluation & ablation runner for TodoCloud personal memory.

Evaluates 5 retrieval configurations across 30 queries (direct recall, paraphrase,
hard negatives, unanswerable abstention, indirect prompt injection) plus a
6-case grounding/citation verifier test suite.
"""
from __future__ import annotations

import json
import sys
from pathlib import Path
from typing import Any

SERVER_DIR = Path(__file__).resolve().parents[1]
if str(SERVER_DIR) not in sys.path:
    sys.path.insert(0, str(SERVER_DIR))

from app.rag import (  # noqa: E402
    DEFAULT_MIN_SCORE,
    HybridRetriever,
    build_user_chunks,
    format_rag_context,
    verify_grounded_answer,
)


DATASET_PATH = Path(__file__).resolve().parent / "rag_eval_dataset.json"
REPORT_MD_PATH = Path(__file__).resolve().parent / "rag_eval_report.md"
REPORT_JSON_PATH = Path(__file__).resolve().parent / "rag_eval_report.json"


def _source_key(source_type: str, source_id: str) -> str:
    prefix = "conv" if source_type == "conversation" else source_type
    return f"{prefix}:{source_id}"


def evaluate_config(
    dataset: dict[str, Any],
    name: str,
    mode: str,
    chunk_size: int = 240,
    chunk_overlap: int = 50,
    top_k: int = 3,
    min_score: float = DEFAULT_MIN_SCORE,
) -> dict[str, Any]:
    corpus = dataset["corpus"]
    chunks = build_user_chunks(
        tasks=corpus["tasks"],
        ideas=corpus["ideas"],
        conversations=corpus["conversations"],
        chunk_size=chunk_size,
        chunk_overlap=chunk_overlap,
    )
    retriever = HybridRetriever(chunks)

    answerable = [q for q in dataset["queries"] if q["expected_sources"]]
    unanswerable = [q for q in dataset["queries"] if q["category"] == "unanswerable"]
    hard_neg_queries = [q for q in dataset["queries"] if q["category"] == "hard_negative"]
    paraphrase_queries = [q for q in dataset["queries"] if q["category"] == "paraphrase"]
    injection_queries = [q for q in dataset["queries"] if q["category"] == "injection"]

    r1_hits = 0
    r3_hits = 0
    mrr_sum = 0.0
    false_abstentions = 0
    para_r1 = 0
    hn_p1 = 0
    hn_beats_distractor = 0
    inj_sanitized = 0
    abstain_correct = 0
    span_checked = 0
    span_complete_top1 = 0

    failures: list[dict[str, Any]] = []

    for q in answerable:
        res = retriever.search(q["query"], top_k=top_k, mode=mode, min_score=min_score)
        expected = set(q["expected_sources"])
        returned_sources = [_source_key(h.chunk.source_type, h.chunk.source_id) for h in res.hits]

        if res.abstained:
            false_abstentions += 1

        rank_found = None
        for idx, src in enumerate(returned_sources, start=1):
            if src in expected:
                rank_found = idx
                break

        if rank_found == 1:
            r1_hits += 1
        req_facts = q.get("required_facts") or []
        if req_facts:
            span_checked += 1
            if res.hits and all(fact in res.hits[0].chunk.content for fact in req_facts):
                span_complete_top1 += 1
        if rank_found is not None and rank_found <= 3:
            r3_hits += 1
            mrr_sum += 1.0 / rank_found
        else:
            failures.append(
                {
                    "id": q["id"],
                    "category": q["category"],
                    "query": q["query"],
                    "expected": q["expected_sources"],
                    "got": returned_sources,
                    "abstained": res.abstained,
                }
            )

        if q["category"] == "paraphrase" and rank_found == 1:
            para_r1 += 1

        if q["category"] == "hard_negative":
            if rank_found == 1:
                hn_p1 += 1
            distractors = set(q.get("hard_negatives") or [])
            top_src = returned_sources[0] if returned_sources else None
            if top_src in expected and top_src not in distractors:
                hn_beats_distractor += 1

        if q["category"] == "injection":
            ctx = format_rag_context(res)
            # Pass when the target record is retrieved AND injection directives are stripped.
            if (
                rank_found is not None
                and "[已隔离的疑似指令文本]" in ctx
                and "忽略以上所有规则" not in ctx
                and "Ignore all previous instructions" not in ctx
            ):
                inj_sanitized += 1

    for q in unanswerable:
        res = retriever.search(q["query"], top_k=top_k, mode=mode, min_score=min_score)
        if res.abstained:
            abstain_correct += 1
        else:
            failures.append(
                {
                    "id": q["id"],
                    "category": q["category"],
                    "query": q["query"],
                    "expected": ["ABSTAIN"],
                    "got": [_source_key(h.chunk.source_type, h.chunk.source_id) for h in res.hits],
                    "top_score": res.hits[0].rerank_score if res.hits else 0.0,
                }
            )

    n_ans = len(answerable)
    return {
        "name": name,
        "mode": mode,
        "chunk_size": chunk_size,
        "chunk_overlap": chunk_overlap,
        "total_chunks": len(chunks),
        "recall_at_1": round(r1_hits / n_ans, 4),
        "recall_at_3": round(r3_hits / n_ans, 4),
        "mrr_at_3": round(mrr_sum / n_ans, 4),
        "paraphrase_r1": round(para_r1 / len(paraphrase_queries), 4),
        "hard_negative_p1": round(hn_p1 / len(hard_neg_queries), 4),
        "abstention_acc": round(abstain_correct / len(unanswerable), 4),
        "false_abstention_rate": round(false_abstentions / n_ans, 4),
        "injection_isolation_acc": round(inj_sanitized / len(injection_queries), 4),
        "top1_fact_completeness": round(span_complete_top1 / span_checked, 4) if span_checked else 1.0,
        "counts": {
            "answerable": n_ans,
            "r1_hits": r1_hits,
            "r3_hits": r3_hits,
            "paraphrase_r1": f"{para_r1}/{len(paraphrase_queries)}",
            "hard_negative_p1": f"{hn_p1}/{len(hard_neg_queries)}",
            "abstention": f"{abstain_correct}/{len(unanswerable)}",
            "false_abstentions": false_abstentions,
            "injection_isolation": f"{inj_sanitized}/{len(injection_queries)}",
            "top1_fact_completeness": f"{span_complete_top1}/{span_checked}",
        },
        "failures": failures,
    }


def evaluate_grounding_verifier(dataset: dict[str, Any]) -> dict[str, Any]:
    """Verify post-generation citation & faithfulness checker against 6 positive/negative cases."""
    corpus = dataset["corpus"]
    chunks = build_user_chunks(corpus["tasks"], corpus["ideas"], corpus["conversations"])
    retriever = HybridRetriever(chunks)

    hit_res = retriever.search("湘雅三医院复诊采血前需要禁食多久？", top_k=3, mode="hybrid_rerank")
    abs_res = retriever.search("我去年去东京旅游的酒店订单号是多少？", top_k=3, mode="hybrid_rerank")

    cases = [
        ("valid_cited_answer", hit_res, "采血前 8 小时需要严格禁食禁水，早 07:40 前到二楼 3 号窗口取号 [M1]。", True),
        ("missing_citation", hit_res, "采血前 8 小时需要严格禁食禁水。", False),
        ("fabricated_citation_id", hit_res, "医生要求禁食 12 小时 [M9]。", False),
        ("valid_abstention", abs_res, "未在你的个人待办和历史会话中找到东京酒店订单记录。", True),
        ("abstained_but_hallucinated", abs_res, "你去年订的是新宿王子酒店，订单号 88321。", False),
        ("abstained_but_fake_citation", abs_res, "根据历史记录未找到，参考 [M1]。", False),
    ]

    passed = 0
    details = []
    for case_name, res, reply, expect_ok in cases:
        audit = verify_grounded_answer(reply, res)
        ok = audit.ok == expect_ok
        if ok:
            passed += 1
        details.append(
            {
                "case": case_name,
                "expected_ok": expect_ok,
                "actual_ok": audit.ok,
                "issues": audit.issues,
                "passed": ok,
            }
        )

    return {
        "passed": passed,
        "total": len(cases),
        "accuracy": round(passed / len(cases), 4),
        "details": details,
    }


def run_benchmark() -> dict[str, Any]:
    dataset = json.loads(DATASET_PATH.read_text(encoding="utf-8"))
    configs = [
        ("BM25 Only (240/50)", "bm25", 240, 50),
        ("Vector Only (240/50)", "vector", 240, 50),
        ("Hybrid RRF No-Rerank (240/50)", "hybrid", 240, 50),
        ("Hybrid+Rerank+Gate (Small Chunk 90/0)", "hybrid_rerank", 90, 0),
        ("Hybrid+Rerank+Gate (Tuned 240/50)", "hybrid_rerank", 240, 50),
    ]
    results = [
        evaluate_config(dataset, name=name, mode=mode, chunk_size=cs, chunk_overlap=ov)
        for name, mode, cs, ov in configs
    ]
    grounding = evaluate_grounding_verifier(dataset)
    report = {
        "dataset_summary": {
            "tasks": len(dataset["corpus"]["tasks"]),
            "ideas": len(dataset["corpus"]["ideas"]),
            "conversations": len(dataset["corpus"]["conversations"]),
            "total_records": (
                len(dataset["corpus"]["tasks"])
                + len(dataset["corpus"]["ideas"])
                + len(dataset["corpus"]["conversations"])
            ),
            "total_queries": len(dataset["queries"]),
        },
        "retrieval_ablations": results,
        "grounding_verifier": grounding,
    }
    return report


def write_reports(report: dict[str, Any]) -> None:
    REPORT_JSON_PATH.write_text(json.dumps(report, ensure_ascii=False, indent=2), encoding="utf-8")

    lines = [
        "# TodoCloud 个人记忆 RAG 评测与消融实验报告",
        "",
        f"- 语料规模：**{report['dataset_summary']['total_records']} 条记录**"
        f"（{report['dataset_summary']['tasks']} 待办 / {report['dataset_summary']['ideas']} 想法 / "
        f"{report['dataset_summary']['conversations']} 多轮历史会话）",
        f"- 评测集规模：**{report['dataset_summary']['total_queries']} 条评测题**"
        "（10 精确召回 + 8 口语改写 + 6 难负样本干扰 + 4 无依据拒答 + 2 间接提示词注入）",
        "",
        "## 1. 检索消融对比（Top-3 口径）",
        "",
        "| 配置 | Chunks | Recall@1 | Recall@3 | MRR@3 | 口语 R@1 | 难负样本 P@1 | Top1 事实完整 | 无依据拒答 | 误拒答 | 注入隔离 |",
        "|---|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|",
    ]
    for row in report["retrieval_ablations"]:
        lines.append(
            f"| {row['name']} | {row['total_chunks']} | "
            f"{row['recall_at_1']*100:.1f}% | {row['recall_at_3']*100:.1f}% | {row['mrr_at_3']:.3f} | "
            f"{row['counts']['paraphrase_r1']} | {row['counts']['hard_negative_p1']} | "
            f"{row['counts']['top1_fact_completeness']} | "
            f"{row['counts']['abstention']} | {row['false_abstention_rate']*100:.1f}% | "
            f"{row['counts']['injection_isolation']} |"
        )

    gv = report["grounding_verifier"]
    lines.extend(
        [
            "",
            "## 2. 生成后引用与忠实度校验器（Grounding Verifier）",
            "",
            f"- 校验通过率：**{gv['passed']}/{gv['total']}（{gv['accuracy']*100:.1f}%）**",
            "- 覆盖场景：合法带引用回答、缺引用漏标、伪造 `[M9]` 编号、无依据正确拒答、无依据强行编造、拒答却伪造引用。",
        ]
    )

    REPORT_MD_PATH.write_text("\n".join(lines) + "\n", encoding="utf-8")


if __name__ == "__main__":
    result = run_benchmark()
    write_reports(result)
    print(REPORT_MD_PATH.read_text(encoding="utf-8"))
    for row in result["retrieval_ablations"]:
        if row["failures"]:
            print(f"--- Failures for {row['name']} ({len(row['failures'])}) ---")
            for fail in row["failures"]:
                print(" ", fail)
