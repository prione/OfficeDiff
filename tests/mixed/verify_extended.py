"""Check the actual entries, coordinates, search, and direction for 50 additional cases."""
from pathlib import Path
from verify import read

words = {
    "edit": ["案 → 変更履歴"],
    "insert": ["空欄 → の追記"],
    "delete": ["案 → 空欄"],
    "space": [],
    "color": ["案"],
    "large": ["案 → 追加の単語を含む長い修正文"],
    "separate": ["案 → 変更履歴", "甲 → 乙"],
}


def check_extended(file="extended.tsv", directory="extended"):
    cases = {f"{ext}-{ext}-{key}" for ext in ("doc", "docx") for key in words}
    cases.update(f"{ext}-{ext}-{op}{rev}" for ext in ("doc", "docx", "xls", "xlsx", "ppt", "pptx")
                 for op in ("01", "10", "11") for rev in ("", "rev"))
    results = []
    for row in read(file):
        key = row[0]
        assert key in cases and row[1] == "OK", row
        cases.remove(key)
        ext, _, op = key.split("-")
        entries = read(Path(directory) / (key + ".tsv"))
        assert len(entries) == int(row[3]) == int(row[5]) and row[4] == row[6], row
        for item in entries:
            x, y, w, h = map(float, item[4:8])
            assert len(item) == 10 and x >= 0 and y >= 0 and w > 0 and h > 0, item
            assert x + w < 1.00001 and y + h < 1.00001, item
        if op in words:
            assert int(row[2]) >= 2 and [e[3] for e in entries] == words[op], (key, entries)
            assert all(e[1] == ("1" if op == "color" else "0") for e in entries), key
            assert row[4] == ("" if op == "space" else "1," + row[2] if op == "separate" else "1"), row
        else:
            reverse = op.endswith("rev")
            assert len(entries) == {"01": 6, "10": 5, "11": 11}[op[:2]] and row[4] == "1", row
            tail = "修正 → v4-3" if reverse else "v4-3 → 修正"
            action = "削除" if reverse else "追加"
            assert sum(tail in e[3] and e[1] == "0" for e in entries) == 1, key
            assert sum("行を" + action in e[3] for e in entries) == int(op[0]) * (4 + int(op[1])), key
            assert sum("列を" + action in e[3] for e in entries) == int(op[1]) * 5, key
        results.append([key, ext, op, row[2], row[3], row[4], " / ".join(e[3] for e in entries)])
    assert not cases, cases
    print(file, len(results), "PASS")
    return results


if __name__ == "__main__":
    check_extended()
