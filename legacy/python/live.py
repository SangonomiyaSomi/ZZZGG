"""实时估值入口。

    python live.py            悬浮窗（置顶，边玩边看）
    python live.py --console  控制台循环输出
    python live.py --once     只读一次当前屏幕

抓的是整块屏幕再找 12×10 板面，所以窗口模式、无边框全屏都能用；
独占全屏抓出来是黑屏，这种情况请把游戏改成「窗口」或「无边框窗口」。

界面用 PySide6-Essentials（约 100 MB）。没装也能用 --console。
"""

from __future__ import annotations

import argparse
import sys

from app import db
from app.live import grab_screen, read_board

_QSS = """
    QWidget { background: #15171b; color: #cfd8e3; }
    QLabel#title { color: #9fb3c8; font: 600 10pt 'Microsoft YaHei UI'; }
    QLabel#status { color: #6b7c8f; font: 9pt 'Microsoft YaHei UI'; }
    QLabel#big  { color: #5fd38d; font: 700 22pt 'Consolas'; }
    QLabel#sub  { color: #6b7c8f; font: 9pt 'Microsoft YaHei UI'; }
    QLabel#con  { color: #c9a227; font: 9pt 'Consolas'; }
    QLabel#cap  { color: #7fb0e0; font: 9pt 'Consolas'; }
    QTextEdit#table {
        background: #0e1013; border: 1px solid #2a3038; border-radius: 4px;
        color: #cfd8e3; font: 9pt 'Consolas'; padding: 6px;
    }
    QLabel#hint { color: #4d5a68; font: 8pt 'Microsoft YaHei UI'; }
"""


def build_window(interval: float = 0.7, region: dict | None = None):
    """造出主窗口，返回 (app, window, worker, render)。测试里可以直接调 render。"""
    from PySide6.QtCore import Qt, QThread, Signal
    from PySide6.QtGui import QKeySequence, QShortcut
    from PySide6.QtWidgets import (
        QApplication, QHBoxLayout, QLabel, QTextEdit, QVBoxLayout, QWidget,
    )

    class Worker(QThread):
        changed = Signal(object)
        lost = Signal()
        failed = Signal(str)

        def __init__(self) -> None:
            super().__init__()
            self._running = True
            self._region = region
            self._interval = interval

        def run(self) -> None:
            try:
                pool = db.load_items()
                hues = db.load_quality_hues()
            except Exception as exc:  # 数据库被 Access 占用等
                self.failed.emit(f"读库失败：{exc}")
                return
            last = None
            while self._running:
                try:
                    bgr = grab_screen(self._region)
                except Exception as exc:
                    self.failed.emit(f"截屏失败：{exc}")
                    self.msleep(2000)
                    continue
                readout = read_board(bgr, pool, hues)
                if readout is not None and readout.signature != last:
                    self.changed.emit(readout)
                    last = readout.signature
                elif readout is None and last is not None:
                    self.lost.emit()
                    last = None
                self.msleep(max(120, int(self._interval * 1000)))

        def stop(self) -> None:
            self._running = False

        def restart(self) -> None:
            """重读数据库：停下当前轮询，重置标志后再启动。"""
            self.stop()
            self.wait(1500)
            self._running = True
            self.start()

    app = QApplication.instance() or QApplication(sys.argv)

    win = QWidget()
    win.setWindowTitle("绝区零赌神 · 实时估值")
    win.setWindowFlags(win.windowFlags() | Qt.WindowStaysOnTopHint)
    win.resize(404, 596)
    win.setStyleSheet(_QSS)

    layout = QVBoxLayout(win)
    layout.setContentsMargins(14, 10, 14, 10)
    layout.setSpacing(4)

    title = QLabel("盲盒实时估值")
    title.setObjectName("title")
    title.setAlignment(Qt.AlignHCenter)
    layout.addWidget(title)

    status = QLabel("等待拍卖界面…")
    status.setObjectName("status")
    status.setAlignment(Qt.AlignHCenter)
    layout.addWidget(status)

    big = QLabel("—")
    big.setObjectName("big")
    big.setAlignment(Qt.AlignHCenter)
    layout.addWidget(big)

    sub = QLabel("整箱期望价值")
    sub.setObjectName("sub")
    sub.setAlignment(Qt.AlignHCenter)
    layout.addWidget(sub)

    row = QHBoxLayout()
    lab_con = QLabel("保守 —")
    lab_con.setObjectName("con")
    lab_cap = QLabel("上限 —")
    lab_cap.setObjectName("cap")
    row.addStretch()
    row.addWidget(lab_con)
    row.addSpacing(20)
    row.addWidget(lab_cap)
    row.addStretch()
    layout.addLayout(row)

    table = QTextEdit()
    table.setObjectName("table")
    table.setReadOnly(True)
    table.setLineWrapMode(QTextEdit.NoWrap)
    table.setPlainText("把游戏切到拍卖界面，程序会自动识别并刷新。")
    layout.addWidget(table, 1)

    hint = QLabel("F5 重读数据库 · 窗口可拖动缩放")
    hint.setObjectName("hint")
    hint.setAlignment(Qt.AlignHCenter)
    layout.addWidget(hint)

    def render(readout) -> None:
        t = readout.totals
        big.setText(f"{t['expected']:,.0f}")
        lab_con.setText(f"保守 {t['conservative']:,.0f}")
        lab_cap.setText(f"上限 {t['bid_cap']:,.0f}")
        lines = []
        for it, est in readout.rows():
            size = f"{it.span_cols}x{it.span_rows}" if it.outline_known else " ? "
            q = it.quality or "?"
            note = " 轮廓?" if not it.outline_known else (" 品质?" if it.quality is None else "")
            lines.append(f"c{it.col:>2}r{it.row:<2} {size:<4}{q:<2}"
                         f"{est.expected:>11,.0f}{note}")
        table.setPlainText("\n".join(lines))
        uniform = any(e.uniform for e in readout.estimates)
        status.setText(f"识别到 {len(readout.items)} 块"
                       + ("　·　爆率未录入，按均匀分布" if uniform else "　·　已按爆率加权"))

    worker = Worker()
    worker.changed.connect(render)
    worker.lost.connect(lambda: (status.setText("等待拍卖界面…"), big.setText("—")))
    worker.failed.connect(lambda msg: status.setText(msg))

    def reload_db() -> None:
        try:
            worker.restart()          # 重新走一遍 load_items / load_quality_hues
            status.setText("已重读数据库…")
        except Exception as exc:
            status.setText(f"重读失败：{exc}")

    QShortcut(QKeySequence("F5"), win).activated.connect(reload_db)

    def close_event(event) -> None:  # noqa: N802
        worker.stop()
        worker.wait(1500)
        event.accept()

    win.closeEvent = close_event
    return app, win, worker, render


def run_gui(interval: float, region: dict | None) -> int:
    app, win, worker, _render = build_window(interval, region)
    win.show()
    worker.start()
    return app.exec()


def run_console(interval: float, once: bool, region: dict | None) -> int:
    from app.live import watch
    watch(interval=interval, once=once, region=region)
    return 0


def main(argv: list[str] | None = None) -> int:
    try:
        sys.stdout.reconfigure(encoding="utf-8")  # type: ignore[attr-defined]
    except Exception:
        pass

    ap = argparse.ArgumentParser(description="绝区零赌神·实时估值")
    ap.add_argument("--console", action="store_true", help="控制台输出")
    ap.add_argument("--once", action="store_true", help="只读一次当前屏幕")
    ap.add_argument("--interval", type=float, default=0.7, help="截屏间隔（秒）")
    args = ap.parse_args(argv)

    if args.console or args.once:
        return run_console(args.interval, args.once, None)
    return run_gui(args.interval, None)


if __name__ == "__main__":
    raise SystemExit(main())
