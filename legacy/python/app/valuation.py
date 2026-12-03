"""估值：把截图识别出的「观察」映射到候选藏品，再算期望价值。

概率口径（与 README 一致）：数据库里存的是先验绝对爆率 w_i，全库之和≈1。
已知线索后，候选集 S 内重新归一化：P(i|S) = w_i / Σ_{j∈S} w_j。

爆率尚未录入（全为 0）时退化为候选集内均匀分布，并显式提醒。
"""

from __future__ import annotations

from dataclasses import dataclass, field

from .db import Item


@dataclass
class Observation:
    """板面上看到的一件藏品。None 表示该维度未知。"""

    quality: str | None = None
    width: int | None = None      # 轮廓未知（虚线框）时留 None
    height: int | None = None
    category: str | None = None
    note: str = ""


@dataclass
class Estimate:
    observation: Observation
    candidates: list[Item] = field(default_factory=list)
    probabilities: list[float] = field(default_factory=list)

    @property
    def expected(self) -> float:
        return sum(p * it.value for p, it in zip(self.probabilities, self.candidates))

    @property
    def low(self) -> float:
        return min((it.value for it in self.candidates), default=0.0)

    @property
    def high(self) -> float:
        return max((it.value for it in self.candidates), default=0.0)

    @property
    def uniform(self) -> bool:
        """候选内是否按均匀分布算的（即爆率没录）。"""
        return not any(it.drop_rate > 0 for it in self.candidates)

    def value_at(self, quantile: float) -> float:
        """按概率累积取分位值，用于「保守估值」。"""
        if not self.candidates:
            return 0.0
        pairs = sorted(zip(self.probabilities, self.candidates), key=lambda t: t[1].value)
        acc, total = 0.0, sum(p for p, _ in pairs) or 1.0
        for p, it in pairs:
            acc += p
            if acc / total >= quantile:
                return it.value
        return pairs[-1][1].value

    def summary(self) -> str:
        if not self.candidates:
            return "无候选（线索组合在库里不存在）"
        return (f"候选 {len(self.candidates)} 件｜期望 {self.expected:,.0f}｜"
                f"区间 {self.low:,.0f}~{self.high:,.0f}"
                + ("｜均匀分布（爆率未录入）" if self.uniform else ""))


def filter_candidates(items: list[Item], obs: Observation) -> list[Item]:
    """按已知维度筛选。未知维度（None）不参与过滤。"""
    out = list(items)
    if obs.quality:
        out = [it for it in out if it.quality == obs.quality]
    if obs.width and obs.height:
        out = [it for it in out if it.width == obs.width and it.height == obs.height]
    if obs.category:
        out = [it for it in out if it.category == obs.category]
    return out


def estimate(items: list[Item], obs: Observation) -> Estimate:
    cands = filter_candidates(items, obs)
    total = sum(it.drop_rate for it in cands)
    if total > 0:
        probs = [it.drop_rate / total for it in cands]
    else:
        probs = [1.0 / len(cands)] * len(cands) if cands else []
    return Estimate(observation=obs, candidates=cands, probabilities=probs)


def estimate_board(items: list[Item], observations: list[Observation]) -> list[Estimate]:
    return [estimate(items, o) for o in observations]


def total_expected(estimates: list[Estimate]) -> float:
    """整箱期望 = 各件期望之和（假设各件线索独立，这是近似）。"""
    return sum(e.expected for e in estimates)


def advice(estimates: list[Estimate], safety: float = 0.8) -> dict[str, float]:
    """给出报价参考。

    - expected：期望价值（长期等价出价）
    - conservative：按概率累积 30% 分位的价值，低于它说明赌得偏激进
    - bid_cap：期望 × safety，超出这个价长期不赚钱
    """
    exp = total_expected(estimates)
    conservative = sum(e.value_at(0.30) for e in estimates)
    return {
        "expected": exp,
        "conservative": conservative,
        "bid_cap": exp * safety,
    }
