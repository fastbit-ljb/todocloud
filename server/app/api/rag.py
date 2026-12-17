"""Authenticated personal-memory RAG search endpoint."""
from typing import Literal

from fastapi import APIRouter, Depends
from pydantic import BaseModel, Field
from sqlalchemy.ext.asyncio import AsyncSession

from app.api.dependencies import get_current_user
from app.core.config import settings
from app.core.rate_limit import enforce_rate_limit
from app.db.models import User
from app.db.session import get_db
from app.rag import (
    DEFAULT_MIN_SCORE,
    DEFAULT_TOP_K,
    format_rag_context,
    retrieve_user_memory,
)


router = APIRouter(prefix="/rag")


class RagSearchRequest(BaseModel):
    query: str = Field(min_length=1, max_length=1000)
    top_k: int = Field(default=DEFAULT_TOP_K, ge=1, le=10)
    mode: Literal["bm25", "vector", "hybrid", "hybrid_rerank"] = "hybrid_rerank"
    min_score: float = Field(default=DEFAULT_MIN_SCORE, ge=0.0, le=1.0)


class RagHitResponse(BaseModel):
    citation_id: str
    chunk_id: str
    source_type: str
    source_id: str
    title: str
    content: str
    bm25_score: float
    vector_score: float
    rrf_score: float
    rerank_score: float
    final_score: float
    matched_terms: list[str]
    injection_sanitized: bool


class RagSearchResponse(BaseModel):
    query: str
    mode: str
    total_chunks: int
    abstained: bool
    abstention_reason: str
    hits: list[RagHitResponse]
    context_preview: str


@router.post("/search", response_model=RagSearchResponse)
async def search_memory(
    payload: RagSearchRequest,
    user: User = Depends(get_current_user),
    db: AsyncSession = Depends(get_db),
) -> RagSearchResponse:
    await enforce_rate_limit("ai-rag-user", str(user.id), settings.ai_rate_limit_per_minute * 4)
    result = await retrieve_user_memory(
        db=db,
        user_id=user.id,
        query=payload.query,
        top_k=payload.top_k,
        mode=payload.mode,
        min_score=payload.min_score,
    )
    return RagSearchResponse(
        query=result.query,
        mode=result.mode,
        total_chunks=result.total_chunks,
        abstained=result.abstained,
        abstention_reason=result.abstention_reason,
        hits=[
            RagHitResponse(
                citation_id=hit.citation_id,
                chunk_id=hit.chunk.chunk_id,
                source_type=hit.chunk.source_type,
                source_id=hit.chunk.source_id,
                title=hit.chunk.title,
                content=hit.chunk.content,
                bm25_score=hit.bm25_score,
                vector_score=hit.vector_score,
                rrf_score=hit.rrf_score,
                rerank_score=hit.rerank_score,
                final_score=hit.final_score,
                matched_terms=hit.matched_terms,
                injection_sanitized=hit.injection_sanitized,
            )
            for hit in result.hits
        ],
        context_preview=format_rag_context(result),
    )
