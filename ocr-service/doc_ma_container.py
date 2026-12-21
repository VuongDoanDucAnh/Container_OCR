import itertools
import math
import re
from statistics import median

GIA_TRI_CHU = {}
_gia_tri = 10
for _chu in "ABCDEFGHIJKLMNOPQRSTUVWXYZ":
    if _gia_tri % 11 == 0:
        _gia_tri += 1
    GIA_TRI_CHU[_chu] = _gia_tri
    _gia_tri += 1

MAU_MA = re.compile(r"^[A-Z]{3}[UJZ][0-9]{7}$")
MAU_MUOI = re.compile(r"^[A-Z]{3}[UJZ][0-9]{6}$")


def so_kiem_tra(muoi_ky_tu):
    tong = 0
    for vi_tri, ky_tu in enumerate(muoi_ky_tu):
        gia_tri = GIA_TRI_CHU[ky_tu] if ky_tu.isalpha() else int(ky_tu)
        tong += gia_tri * (2 ** vi_tri)
    return (tong % 11) % 10


def ma_hop_le(ma):
    return bool(MAU_MA.fullmatch(ma)) and so_kiem_tra(ma[:10]) == int(ma[10])


def _goc_chu_dao(khung):
    if len(khung) < 2:
        return 0.0
    cac_goc = []
    for i, a in enumerate(khung):
        gan_nhat = None
        khoang_cach_nho_nhat = 1e18
        for j, b in enumerate(khung):
            if i == j:
                continue
            kc = math.hypot(a["x"] - b["x"], a["y"] - b["y"])
            if kc < khoang_cach_nho_nhat:
                khoang_cach_nho_nhat = kc
                gan_nhat = b
        goc = math.atan2(gan_nhat["y"] - a["y"], gan_nhat["x"] - a["x"]) % math.pi
        cac_goc.append(goc)
    s = sum(math.sin(2 * g) for g in cac_goc)
    c = sum(math.cos(2 * g) for g in cac_goc)
    return math.atan2(s, c) / 2


def _chia_dong(khung, goc):
    co, si = math.cos(-goc), math.sin(-goc)
    diem = []
    for k in khung:
        diem.append((k["x"] * co - k["y"] * si, k["x"] * si + k["y"] * co, k))
    kich_thuoc = sorted(math.sqrt(k["w"] * k["h"]) for k in khung)[len(khung) // 2]
    diem.sort(key=lambda d: d[1])
    cac_dong = []
    for d in diem:
        if cac_dong and abs(d[1] - cac_dong[-1]["tb"]) <= 0.55 * kich_thuoc:
            cac_dong[-1]["ds"].append(d)
            cac_dong[-1]["tb"] = sum(p[1] for p in cac_dong[-1]["ds"]) / len(cac_dong[-1]["ds"])
        else:
            cac_dong.append({"ds": [d], "tb": d[1]})
    ket_qua = []
    for dong in cac_dong:
        dong["ds"].sort(key=lambda d: d[0])
        ket_qua.append([d[2] for d in dong["ds"]])
    return ket_qua


def _cac_chuoi_ung_vien(khung):
    goc = _goc_chu_dao(khung)
    ung_vien = []
    for huong in (0.0, math.pi):
        cac_dong = _chia_dong(khung, goc + huong)
        for do_dai in (1, 2, 3):
            for i in range(len(cac_dong) - do_dai + 1):
                nhom = cac_dong[i:i + do_dai]
                chuoi = list(itertools.chain.from_iterable(nhom))
                bien = list(itertools.accumulate(len(d) for d in nhom))[:-1]
                ung_vien.append((chuoi, bien))
    return ung_vien


def _cua_so_hop_le(dau, do_dai, bien):
    for b in bien:
        if dau < b < dau + do_dai and b - dau != 4:
            return False
    return True


TO_LETTER = {"0": "O", "1": "I", "5": "S", "8": "B", "2": "Z", "6": "G"}
TO_DIGIT = {"O": "0", "I": "1", "S": "5", "B": "8", "Z": "2", "G": "6", "D": "0"}


def _ep_kieu(ky_tu):
    ket_qua = []
    for vi_tri, c in enumerate(ky_tu):
        if vi_tri < 4:
            if c.isalpha():
                ket_qua.append(c)
            elif c in TO_LETTER:
                ket_qua.append(TO_LETTER[c])
            else:
                return None
        else:
            if c.isdigit():
                ket_qua.append(c)
            elif c in TO_DIGIT:
                ket_qua.append(TO_DIGIT[c])
            else:
                return None
    return "".join(ket_qua)


def _doan_thieu_mot_so(cua_so):
    if len(cua_so) != 10:
        return []
    buoc = sorted(math.hypot(a["x"] - b["x"], a["y"] - b["y"]) for a, b in zip(cua_so, cua_so[1:]))
    chuan = buoc[len(buoc) // 2]
    if chuan <= 0:
        return []
    cac_khe = [
        i for i, (a, b) in enumerate(zip(cua_so, cua_so[1:]))
        if 1.6 * chuan <= math.hypot(a["x"] - b["x"], a["y"] - b["y"]) <= 2.7 * chuan
    ]
    if len(cac_khe) != 1:
        return []
    vi_tri = cac_khe[0] + 1
    if vi_tri < 5:
        return []
    ky_tu = [k["c"] for k in cua_so]
    ket_qua = []
    for so in "0123456789":
        ma = "".join(ky_tu[:vi_tri]) + so + "".join(ky_tu[vi_tri:])
        if ma_hop_le(ma):
            ket_qua.append(ma)
    return ket_qua if len(ket_qua) == 1 else []


def _lien_tuc(cua_so):
    buoc = [math.hypot(a["x"] - b["x"], a["y"] - b["y"]) for a, b in zip(cua_so, cua_so[1:])]
    trong_day_so = buoc[:3] + buoc[4:]
    chuan = sorted(trong_day_so)[len(trong_day_so) // 2]
    if chuan <= 0:
        return False
    return all(b <= 1.6 * chuan for b in trong_day_so)


def _giu_ung_vien(cac_ma, ma, khung, cach, can_xac_nhan):
    diem = sum(k["s"] for k in khung) / len(khung)
    truoc = cac_ma.get(ma)
    if truoc is None or diem > truoc["diem"]:
        cac_ma[ma] = {
            "ma": ma, "diem": diem, "cach": cach, "can_xac_nhan": can_xac_nhan, "khung": khung,
        }


def co_du_bang_chung(ung_vien):
    if ung_vien["can_xac_nhan"] or ung_vien["cach"] != "doc_du_11":
        return False
    khung = ung_vien["khung"]
    if len(khung) != 11 or any(k["s"] < 0.55 for k in khung):
        return False
    if any(k["s"] < 0.80 for k in khung[:4]):
        return False
    for nhom in (khung[:4], khung[4:10]):
        buoc = [math.hypot(a["x"] - b["x"], a["y"] - b["y"]) for a, b in zip(nhom, nhom[1:])]
        chuan = median(buoc)
        if chuan <= 0 or any(not 0.5 * chuan <= b <= 2.0 * chuan for b in buoc):
            return False
    return True


def tim_cum_ky_tu(khung):
    if len(khung) < 5:
        return None
    tot_nhat = None
    for chuoi, bien in _cac_chuoi_ung_vien(khung):
        for dau, ky_tu in enumerate(chuoi):
            if not ky_tu["c"].isalpha():
                continue
            for do_dai in range(5, min(12, len(chuoi) - dau) + 1):
                if not _cua_so_hop_le(dau, do_dai, bien):
                    continue
                cum = chuoi[dau:dau + do_dai]
                so_chu = next((i for i, k in enumerate(cum) if k["c"].isdigit()), len(cum))
                so_so = do_dai - so_chu
                if not (2 <= so_chu <= 4 and 3 <= so_so <= 8):
                    continue
                if any(not k["c"].isdigit() for k in cum[so_chu:]):
                    continue
                so_khop = so_chu + min(so_so, 7)
                diem = sum(k["s"] for k in cum) / do_dai
                khoa = (so_khop, cum[so_chu - 1]["c"] in "UJZ", do_dai <= 11, diem)
                if tot_nhat is None or khoa > tot_nhat[0]:
                    tot_nhat = (khoa, cum)
    return tot_nhat


def doc_cac_ma(khung):
    if len(khung) < 10:
        return []
    ung_vien = _cac_chuoi_ung_vien(khung)
    cac_ma = {}
    for chuoi, bien in ung_vien:
        ky_tu = [k["c"] for k in chuoi]
        for dau in range(0, len(chuoi) - 10):
            if not _cua_so_hop_le(dau, 11, bien):
                continue
            ma = "".join(ky_tu[dau:dau + 11])
            if ma_hop_le(ma):
                _giu_ung_vien(cac_ma, ma, chuoi[dau:dau + 11], "doc_du_11", False)
    if cac_ma:
        return list(cac_ma.values())
    for chuoi, bien in ung_vien:
        ky_tu = [k["c"] for k in chuoi]
        for dau in range(0, len(chuoi) - 10):
            if not _cua_so_hop_le(dau, 11, bien):
                continue
            tho = ky_tu[dau:dau + 11]
            ma = _ep_kieu(tho)
            if ma is None or sum(1 for a, b in zip(tho, ma) if a != b) > 1:
                continue
            if ma_hop_le(ma):
                _giu_ung_vien(cac_ma, ma, chuoi[dau:dau + 11], "ep_kieu_theo_vi_tri", True)
    if cac_ma:
        return list(cac_ma.values())
    for chuoi, bien in ung_vien:
        for dau in range(0, len(chuoi) - 9):
            if not _cua_so_hop_le(dau, 10, bien):
                continue
            cua_so = chuoi[dau:dau + 10]
            for ma in _doan_thieu_mot_so(cua_so):
                _giu_ung_vien(cac_ma, ma, cua_so, "suy_ra_so_thieu", True)
    if cac_ma:
        return list(cac_ma.values())
    for chuoi, bien in ung_vien:
        ky_tu = [k["c"] for k in chuoi]
        for dau in range(0, len(chuoi) - 9):
            if not _cua_so_hop_le(dau, 10, bien):
                continue
            muoi = "".join(ky_tu[dau:dau + 10])
            if not MAU_MUOI.match(muoi) or not _lien_tuc(chuoi[dau:dau + 10]):
                continue
            diem = sum(k["s"] for k in chuoi[dau:dau + 10]) / 10
            if diem < 0.5:
                continue
            if dau + 10 < len(chuoi) and _cua_so_hop_le(dau, 11, bien):
                c = ky_tu[dau + 10]
                if c.isdigit() or c in TO_DIGIT:
                    continue
            ma = muoi + str(so_kiem_tra(muoi))
            _giu_ung_vien(cac_ma, ma, chuoi[dau:dau + 10], "suy_ra_so_kiem_tra", True)
    return list(cac_ma.values())


def doc_ma(khung):
    return max(doc_cac_ma(khung), key=lambda ung_vien: ung_vien["diem"], default=None)
