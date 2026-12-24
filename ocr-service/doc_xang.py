import re
from collections import Counter
from dataclasses import dataclass
from decimal import Decimal
from itertools import combinations

import cv2


MAN_LED = "MAN_LED"
DONG_HO_CO = "DONG_HO_CO"
KHONG_RO = "KHONG_RO"
NGUONG_SAI_LECH_PHAN_TRAM = Decimal("1")
MAU_SO = re.compile(r"(?P<so>[0-9]+(?:[ .,][0-9]+)*)(?:\s*(?:VND(?:\s*/\s*L)?|L[IÍ]T|L|Đ|₫))?", re.I)


@dataclass(frozen=True)
class UngVienSo:
    chuoi: str
    chu_so: str
    x: float
    y: float
    cao: float
    diem: float


def tien_xu_ly_xang(anh):
    xam = cv2.cvtColor(anh, cv2.COLOR_BGR2GRAY)
    clahe = cv2.createCLAHE(clipLimit=2.0, tileGridSize=(8, 8))
    return (
        cv2.cvtColor(xam, cv2.COLOR_GRAY2BGR),
        cv2.cvtColor(anh[:, :, 1], cv2.COLOR_GRAY2BGR),
        cv2.cvtColor(clahe.apply(xam), cv2.COLOR_GRAY2BGR),
    )


def trich_xuat_ung_vien(cac_hop, kich_thuoc, goc=(0, 0)):
    cao, rong = kich_thuoc[:2]
    cac_so = []
    for hop in cac_hop:
        mau = MAU_SO.fullmatch(" ".join(hop["text"].split()))
        if mau is None or hop["confidence"] < 0.45:
            continue
        chuoi = mau["so"]
        chu_so = re.sub(r"\D", "", chuoi)
        if not 4 <= len(chu_so) <= 9:
            continue
        xs, ys = zip(*hop["box"])
        cac_so.append(UngVienSo(
            chuoi, chu_so,
            ((min(xs) + max(xs)) / 2 + goc[0]) / rong,
            ((min(ys) + max(ys)) / 2 + goc[1]) / cao,
            (max(ys) - min(ys)) / cao, float(hop["confidence"]),
        ))
    return sorted(cac_so, key=lambda so: so.diem, reverse=True)[:18]


def ba_dong_hien_thi(a, b, c):
    return (
        b.y - a.y >= max(0.012, 0.60 * max(a.cao, b.cao))
        and c.y - b.y >= max(0.012, 0.60 * max(b.cao, c.cao))
        and c.y - a.y <= 0.55
        and max(a.x, b.x, c.x) - min(a.x, b.x, c.x) <= 0.34
    )


def doc_so_lit(so):
    chuoi = so.chuoi.replace(" ", "").replace(",", ".")
    if re.fullmatch(r"\d+\.\d{1,4}", chuoi):
        return Decimal(chuoi), "DAU_THAP_PHAN"
    return Decimal(so.chu_so).scaleb(-3), "GIA_DINH_BA_SO_LE"


def cung_vi_tri(a, b):
    return abs(a.x - b.x) <= 0.15 and abs(a.y - b.y) <= max(0.02, 0.55 * max(a.cao, b.cao))


def ket_hop_dien_tu(cac_luot):
    cac_so = []
    for luot in cac_luot:
        for so in luot:
            if not any(cu.chuoi == so.chuoi and cung_vi_tri(cu, so) for cu in cac_so):
                cac_so.append(so)
    so_phieu = {
        so: sum(any(muc.chu_so == so.chu_so and cung_vi_tri(so, muc) for muc in luot) for luot in cac_luot)
        for so in cac_so
    }
    ket_qua = {}
    co_ba_dong = False
    for a, b, c in combinations(sorted(cac_so, key=lambda so: so.y), 3):
        if not ba_dong_hien_thi(a, b, c):
            continue
        so_lit, cach_doc_lit = doc_so_lit(b)
        don_gia = int(c.chu_so)
        if not 0 < so_lit <= 2000 or not 5000 <= don_gia <= 50000:
            continue
        co_ba_dong = True
        thanh_tien_tinh = so_lit * don_gia
        he_so = min((1, 10, 100, 1000), key=lambda hs: abs(int(a.chu_so) * hs - thanh_tien_tinh))
        thanh_tien_doc = int(a.chu_so) * he_so
        sai_lech = abs(Decimal(thanh_tien_doc) - thanh_tien_tinh) / max(thanh_tien_tinh, 1) * 100
        phieu = (so_phieu[a], so_phieu[b], so_phieu[c])
        khoa_xep_hang = (sai_lech, -min(phieu), -sum(phieu), cach_doc_lit != "DAU_THAP_PHAN")
        khoa = (so_lit, don_gia, thanh_tien_doc)
        cu = ket_qua.get(khoa)
        if cu is None or khoa_xep_hang < cu[0]:
            ket_qua[khoa] = (khoa_xep_hang, {
                "so_lit": so_lit,
                "don_gia": don_gia,
                "chuoi_thanh_tien": a.chuoi,
                "thanh_tien_doc": thanh_tien_doc,
                "thanh_tien_tinh": thanh_tien_tinh.quantize(Decimal("0.01")),
                "he_so_gia_dinh": he_so,
                "sai_lech_phan_tram": sai_lech.quantize(Decimal("0.0001")),
                "khop_so_lieu": sai_lech <= NGUONG_SAI_LECH_PHAN_TRAM,
                "cach_doc_so_lit": cach_doc_lit,
            })
    return co_ba_dong, sorted(ket_qua.values(), key=lambda muc: muc[0])


def voting_dong_ho_co(cac_luot):
    cac_phieu = []
    for luot in cac_luot:
        ds = {so.chu_so: so for so in luot if 5 <= len(so.chu_so) <= 9 and 0.12 <= so.y <= 0.80}
        if len(ds) == 1:
            cac_phieu.append(next(iter(ds.values())))
    if len(cac_phieu) < 2:
        return []
    if any(not cung_vi_tri(a, b) for a, b in combinations(cac_phieu, 2)):
        return []
    return Counter(so.chu_so for so in cac_phieu).most_common()


def tong_hop_xang(cac_luot):
    du_lieu = {"loai_anh": KHONG_RO, "can_xac_nhan": True}
    ket_qua = {"trang_thai": "KHONG_DOC_DUOC", "ma_ly_do": "KHONG_DU_DU_LIEU", "du_lieu": du_lieu}
    co_ba_dong, ket_qua_led = ket_hop_dien_tu(cac_luot)
    if co_ba_dong:
        du_lieu["loai_anh"] = MAN_LED
        if not ket_qua_led:
            return ket_qua
        khoa, tot_nhat = ket_qua_led[0]
        canh_tranh = [
            muc for khoa_khac, muc in ket_qua_led[1:]
            if muc["khop_so_lieu"] and (khoa_khac[1] <= khoa[1] or khoa_khac[1] <= -2)
        ]
        if tot_nhat["khop_so_lieu"] and canh_tranh:
            du_lieu["ung_vien_dien_tu"] = [tot_nhat, *canh_tranh[:3]]
            ket_qua.update(trang_thai="MAU_THUAN", ma_ly_do="NHIEU_BO_SO_LIEU")
        else:
            du_lieu.update(tot_nhat)
            ly_do = "KHOP_SO_HOC_CAN_DOI_CHIEU" if tot_nhat["khop_so_lieu"] else "SO_LIEU_KHONG_KHOP"
            ket_qua.update(trang_thai="CAN_XAC_NHAN", ma_ly_do=ly_do)
        return ket_qua

    ket_qua_co = voting_dong_ho_co(cac_luot)
    if not ket_qua_co:
        return ket_qua
    chi_so, phieu = ket_qua_co[0]
    du_lieu.update(
        loai_anh=DONG_HO_CO,
        so_phieu=phieu,
        tong_phuong_phap=len(cac_luot),
        dong_thuan_phan_tram=round(100 * phieu / len(cac_luot), 2),
        ung_vien_chi_so=[{"chi_so": so, "so_phieu": n} for so, n in ket_qua_co],
    )
    if len(ket_qua_co) > 1 and ket_qua_co[1][1] == phieu:
        ket_qua.update(trang_thai="MAU_THUAN", ma_ly_do="VOTING_HOA")
    elif any(chi_so.endswith(khac) or khac.endswith(chi_so) for khac, _ in ket_qua_co[1:]):
        ket_qua.update(trang_thai="MAU_THUAN", ma_ly_do="CHENH_SO_CHU_SO")
    elif phieu >= 2:
        du_lieu["chi_so_cong_don"] = chi_so
        ket_qua.update(trang_thai="CAN_XAC_NHAN", ma_ly_do="DOI_CHIEU_CHI_SO_CONG_DON")
    return ket_qua


def doc_nhien_lieu(anh, goi_ocr):
    cao, rong = anh.shape[:2]
    luot_goc = trich_xuat_ung_vien(goi_ocr(anh), anh.shape)
    cac_luot = [luot_goc]
    co_ba_dong = ket_hop_dien_tu(cac_luot)[0]
    if co_ba_dong or len(luot_goc) >= 3:
        vung = anh
        trai, tren = 0, 0
    else:
        trai, tren = int(rong * 0.08), int(cao * 0.13)
        vung = anh[tren:int(cao * 0.80), trai:int(rong * 0.94)]
        if vung.size == 0:
            vung, trai, tren = anh, 0, 0
    for bien_the in tien_xu_ly_xang(vung):
        cac_luot.append(trich_xuat_ung_vien(goi_ocr(bien_the), anh.shape, (trai, tren)))
    return tong_hop_xang(cac_luot)
