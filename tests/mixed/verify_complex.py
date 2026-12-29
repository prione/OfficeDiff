"""Verify direction, move types, changed words, highlights and page boundaries."""
from pathlib import Path
from verify import read

cases = {
    "doc": ("long", "split", "repeat", "nested", "multipage", "move"),
    "ppt": ("move",),
    "xls": ("move", "merged"),
}
labels = {"long": "長い段落内の2か所", "split": "段落の分割・結合と単語修正",
          "repeat": "同じ文の削除と別の行の追加", "nested": "入れ子の表",
          "multipage": "改ページをまたぐ表と末尾の変更", "move": "行・列移動とセル変更",
          "merged": "結合範囲の変更のみ"}


def check_complex(file="complex.tsv", directory="extended"):
    pending = {f"{ext}-{ext}-{case}{suffix}"
               for old, tests in cases.items() for ext in (old, old + "x")
               for case in tests for suffix in ("", "rev")}
    results = []
    for line in read(file):
        key = line[0]
        assert key in pending and line[1] == "OK", line
        pending.remove(key)
        ext, _, name = key.split("-")
        reverse = name.endswith("rev")
        if reverse:
            name = name[:-3]
        entries = read(Path(directory) / (key + ".tsv"))
        assert len(entries) == int(line[3]) == int(line[5]), line
        assert line[4] == line[6] == ",".join(dict.fromkeys(e[0] for e in entries)), line
        for e in entries:
            x, y, w, h = map(float, e[4:8])
            assert w > 0 and h > 0 and x >= 0 and y >= 0 and x + w <= 1.00001 and y + h <= 1.00001, e
            assert max(map(int, e[8:])) >= 0, e

        def change(a, b):
            return b + " → " + a if reverse else a + " → " + b

        details = [e[3] for e in entries]
        operation = "削除" if reverse else "追加"
        if name in ("long", "split", "repeat"):
            assert all(e[1] == "0" for e in entries), entries
        if name == "long":
            assert details == [change("案", "変更履歴"), change("甲", "乙")], entries
            assert int(line[2]) >= 3 and line[4] == "1," + line[2], line
        elif name == "split":
            assert details == [change("申請", "依頼")], entries
        elif name == "repeat":
            assert details == [change("確認", "空欄"), change("空欄", "追記")], entries
            assert float(entries[0][5]) < float(entries[1][5]), entries
            assert [e[8:] for e in entries] == ([["-1", "0"], ["0", "-1"]] if reverse else
                                                 [["0", "-1"], ["-1", "0"]]), entries
        elif name == "nested":
            assert len(details) == 2 and all("表の行を" + operation in d for d in details), entries
            assert details == ["表の行を" + operation + "　" + v for v in ("追加分", "8")], details
        elif name == "multipage":
            assert len(details) == 4 and all("表の行を" + operation in d for d in details[:3]), entries
            assert details[:3] == ["表の行を" + operation + "　" + v for v in ("共通", "新規", "確認")], details
            assert change("確認", "保留") in details[3] and entries[3][1] == "0", entries
            assert line[4] == "2,3", line
            assert int(entries[-1][0]) > int(entries[0][0]) and int(line[2]) >= 3, entries
        elif name == "move":
            assert len(entries) == 3 and all(min(map(int, e[8:])) >= 0 for e in entries), entries
            assert any("行を移動" in d and change("3", "5") in d for d in details), entries
            location = change("B", "D") if ext.startswith("xls") else change("2", "4")
            assert any("列を移動" in d and location in d for d in details), entries
            changed = [e for e in entries if e[1] == "0"]
            assert len(changed) == 1 and change("確認", "保留") in changed[0][3], entries
            if ext.startswith("xls"):
                assert changed[0][2].endswith(change("B3", "D5")), entries
        elif name == "merged":
            assert details == ["セル結合　" + change("2×2", "3×2")], entries
        if name in ("nested", "multipage"):
            for e in entries[:2 if name == "nested" else 3]:
                assert int(e[9 if reverse else 8]) == -1 and int(e[8 if reverse else 9]) >= 0, e
        results.append([key, ext, labels[name], "逆" if reverse else "正", line[2], line[3], line[4],
                        " / ".join(details)])
    assert not pending, pending
    print(file, len(results), "PASS")
    return results


if __name__ == "__main__":
    check_complex()
