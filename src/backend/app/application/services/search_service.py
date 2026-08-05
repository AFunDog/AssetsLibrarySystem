from __future__ import annotations

import logging
from http import HTTPStatus
from typing import Any

from app.core.config import get_settings
from app.schemas.search import (
    SearchIndexRequest,
    SearchIndexResponse,
    SearchQueryRequest,
    SearchQueryResponse,
    SearchQueryResultItem,
)

logger = logging.getLogger(__name__)


class SearchService:
    def __init__(self) -> None:
        settings = get_settings()
        self._dashscope_api_key = settings.dashscope_api_key

    def vectorize(self, payload: SearchIndexRequest) -> SearchIndexResponse:
        if not self._dashscope_api_key:
            raise RuntimeError("DashScope API Key 未配置，无法执行向量化（请在 src/backend/.env 配置 DASHSCOPE_API_KEY）")

        import dashscope
        import numpy as np

        dim_info = f", dim={payload.embedding_dimensions}" if payload.embedding_dimensions is not None else ""
        logger.info(
            "向量化请求: model=%s, asset=%s%s",
            payload.model,
            payload.asset_name,
            dim_info,
        )

        request_args = {
            "api_key": self._dashscope_api_key or None,
            "model": payload.model,
            "input": payload.description,
            "timeout": 300,
        }
        if payload.embedding_dimensions is not None:
            request_args["dimension"] = payload.embedding_dimensions

        try:
            response = dashscope.TextEmbedding.call(**request_args)
        except Exception as exc:
            logger.error("DashScope 向量化调用异常: %s", exc)
            raise RuntimeError(f"DashScope 向量化失败：{exc}") from exc

        if response.status_code != HTTPStatus.OK:
            logger.error(
                "DashScope 向量化返回错误: status=%s, response=%s",
                response.status_code,
                response,
            )
            raise RuntimeError(f"DashScope 向量化失败：{response}")

        embeddings = response.output["embeddings"]
        if not embeddings:
            logger.error("DashScope 返回空向量: model=%s", payload.model)
            raise RuntimeError("DashScope 返回空向量。")

        vector = np.asarray(embeddings[0]["embedding"], dtype=np.float32)
        token_usage = _extract_token_usage(response)

        embedding_model = _format_embedding_model(payload.model, payload.embedding_dimensions)
        logger.info(
            "向量化完成: asset=%s, dim=%s, model=%s, tokens=%s",
            payload.asset_name,
            vector.shape[0],
            embedding_model,
            token_usage,
        )
        return SearchIndexResponse(
            asset_id=payload.asset_id,
            asset_name=payload.asset_name,
            asset_format=payload.asset_format,
            asset_path=payload.asset_path,
            description=payload.description,
            vector=[float(item) for item in vector.tolist()],
            vector_dim=int(vector.shape[0]),
            embedding_model=embedding_model,
            token_usage=token_usage,
        )

    def rerank(self, payload: SearchQueryRequest) -> SearchQueryResponse:
        if not self._dashscope_api_key:
            raise RuntimeError("DashScope API Key 未配置，无法执行重排（请在 src/backend/.env 配置 DASHSCOPE_API_KEY）")

        import dashscope

        candidates = payload.candidates
        # 防御：描述文本为空的候选用占位符替代（保持索引对齐），
        # 避免 DashScope 对空字符串报 "text input should not be empty" 400。
        # 正常数据应由 C# 管道层过滤，这里仅作最后防线。
        descriptions = [
            (candidate.description or "").strip() or "（该素材暂无描述文本）"
            for candidate in candidates
        ]
        logger.info(
            "重排序请求: model=%s, query_len=%s, candidates=%s",
            payload.model,
            len(payload.query),
            len(candidates),
        )

        try:
            response = dashscope.TextReRank.call(
                api_key=self._dashscope_api_key or None,
                model=payload.model,
                query=payload.query,
                documents=descriptions,
                top_n=len(descriptions),
                return_documents=False,
                timeout=300,
            )
        except Exception as exc:
            logger.error("DashScope 重排序调用异常: %s", exc)
            raise RuntimeError(f"DashScope 重排序失败：{exc}") from exc

        if response.status_code != HTTPStatus.OK:
            logger.error(
                "DashScope 重排序返回错误: status=%s, response=%s",
                response.status_code,
                response,
            )
            raise RuntimeError(f"DashScope 重排序失败：{response}")

        results = response.output["results"]
        scores = [0.0] * len(descriptions)
        for result in results:
            try:
                index = int(result["index"])
            except (KeyError, TypeError, ValueError) as exc:
                raise RuntimeError(f"DashScope 重排序结果缺少有效 index: {result}") from exc
            if index < 0 or index >= len(scores):
                raise RuntimeError(
                    f"DashScope 重排序返回越界 index={index}，候选数={len(scores)}"
                )
            scores[index] = float(result["relevance_score"])
        token_usage = _extract_token_usage(response)

        ranked_items = []
        for candidate, rerank_score in zip(candidates, scores, strict=True):
            ranked_items.append(
                SearchQueryResultItem(
                    candidate_id=candidate.candidate_id,
                    asset_id=candidate.asset_id,
                    asset_name=candidate.asset_name,
                    asset_format=candidate.asset_format,
                    asset_path=candidate.asset_path,
                    description=candidate.description,
                    tags=candidate.tags,
                    generated_at=candidate.generated_at,
                    embedding_similarity=None,
                    vector_distance=None,
                    rerank_score=rerank_score,
                    combined_score=rerank_score,
                )
            )

        ranked_items.sort(key=lambda item: item.combined_score if item.combined_score is not None else item.rerank_score, reverse=True)

        top_score = ranked_items[0].rerank_score if ranked_items else 0
        logger.info(
            "重排序完成: candidates=%s, returned=%s, top_score=%.4f, tokens=%s",
            len(candidates),
            min(payload.final_top_k, len(ranked_items)),
            top_score,
            token_usage,
        )
        return SearchQueryResponse(
            query=payload.query,
            final_top_k=min(payload.final_top_k, len(ranked_items)),
            rerank_model=payload.model,
            results=ranked_items[: payload.final_top_k],
            token_usage=token_usage,
        )


def _format_embedding_model(model: str, embedding_dimensions: int | None) -> str:
    if embedding_dimensions is None:
        return model
    return f"{model}@{embedding_dimensions}d"


def _extract_token_usage(response: Any) -> int | None:
    usage = getattr(response, "usage", None)
    if usage is None and isinstance(response, dict):
        usage = response.get("usage")
    if usage is None:
        try:
            usage = response["usage"]
        except (KeyError, TypeError):
            return None

    if isinstance(usage, dict):
        for key in ("total_tokens", "input_tokens", "tokens"):
            value = usage.get(key)
            if isinstance(value, int):
                return value
            if isinstance(value, str) and value.isdigit():
                return int(value)
        return None

    total_tokens = getattr(usage, "total_tokens", None)
    if isinstance(total_tokens, int):
        return total_tokens
    input_tokens = getattr(usage, "input_tokens", None)
    if isinstance(input_tokens, int):
        return input_tokens
    return None