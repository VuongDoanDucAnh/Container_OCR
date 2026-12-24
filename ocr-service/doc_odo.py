import re
from dataclasses import dataclass
from decimal import Decimal

import cv2
import numpy as np


ODO_TONG = "ODO_TONG"
TRIP = "TRIP"
KHONG_RO = "KHONG_RO"
MAU_NHAN = re.compile(r"\b(?P<nhan>ODO|TRIP(?:\s*[AB])?)\b")
MAU_CHI_SO = r"(?P<chi_so>\d(?:[\d ]*\d)?(?:[.,]\d+)?)"
MAU_SO = re.compile(rf"{MAU_CHI_SO}\s*(?P<don_vi>KM)?")
MAU_SO_CO_NHAN = re.compile(rf"{MAU_NHAN.pattern}\s*[:=]?\s*{MAU_CHI_SO}\s*(?P<don_vi>KM)?")


@dataclass(frozen=True)
class UngVienOdo:
    loai_chi_so: str
    chi_so: str
    don_vi: str | None
    do_tin_cay: float


def cat_vung_chi_so(anh):
    cao, rong = anh.shape[:2]
    return anh[int(cao * 0.40):int(cao * 0.83), int(rong * 0.02):int(rong * 0.70)].copy()


def cat_dai_odo(anh):
    cao, rong = anh.shape[:2]
    if rong >= cao:
        return anh[int(cao * 0.51):int(cao * 0.76), :int(rong * 0.66)]
    return anh[int(cao * 0.32):int(cao * 0.83), :]


def tim_cac_dong_sang(xam, kich_thuoc):
    h, w = xam.shape
    nen = cv2.morphologyEx(xam, cv2.MORPH_OPEN, np.ones((kich_thuoc, kich_thuoc), np.uint8))
    net = cv2.subtract(xam, nen)
    nguong = max(18, float(np.percentile(net, 93)))
    mat_na = cv2.inRange(net, nguong, 255)
    mat_na = cv2.morphologyEx(mat_na, cv2.MORPH_CLOSE,
                             np.ones((max(3, h // 12), max(5, w // 28)), np.uint8))
    cac_vung, _ = cv2.findContours(mat_na, cv2.RETR_EXTERNAL, cv2.CHAIN_APPROX_SIMPLE)
    ung_vien = []
    for duong_bien in cac_vung:
        (x, y), (a, b), goc = cv2.minAreaRect(duong_bien)
        dai, ngan = max(a, b), min(a, b)
        goc = goc if a >= b else goc - 90
        if not (0.14 * w <= dai <= 0.56 * w and 0.06 * h <= ngan <= 0.48 * h
                and dai >= 2.5 * ngan and 0.18 * h <= y <= 0.85 * h and abs(goc) <= 14):
            continue
        diem = dai * (1 - abs(y / h - 0.55))
        ung_vien.append((diem, x, y, dai, ngan, goc))
    return ung_vien


def tim_dong_chi_so(vung):
    rong = vung.shape[1]
    ti_le = min(1.0, 640 / rong)
    mau = cv2.resize(vung, None, fx=ti_le, fy=ti_le, interpolation=cv2.INTER_AREA)
    xam = cv2.cvtColor(mau, cv2.COLOR_BGR2GRAY)
    h = xam.shape[0]
    ung_vien = tim_cac_dong_sang(xam, max(5, h // 8) | 1)
    if not ung_vien:
        ung_vien = tim_cac_dong_sang(xam, max(5, h // 2) | 1)
    if not ung_vien:
        return None
    ung_vien.sort(reverse=True)
    tot_nhat = ung_vien[0]
    if len(ung_vien) > 1 and ung_vien[1][0] >= 0.85 * tot_nhat[0] \
            and abs(ung_vien[1][2] - tot_nhat[2]) > 0.15 * h:
        return None
    _, x, y, dai, ngan, goc = tot_nhat
    return x / ti_le, y / ti_le, dai / ti_le, ngan / ti_le, goc


def chuan_bi_vung_odo(anh, canh_dai):
    vung = cat_dai_odo(anh)
    if not vung.size:
        vung = anh
    cao, rong = vung.shape[:2]
    dong = tim_dong_chi_so(vung) if min(cao, rong) >= 40 else None
    if dong is not None:
        x, y, dai, ngan, goc = dong
        trai = max(0, int(x - dai))
        phai = min(rong, int(x + 0.90 * dai) + 1)
        tren = max(0, int(y - 1.65 * ngan - abs(goc) * dai / 90))
        duoi = min(cao, int(y + 1.65 * ngan + abs(goc) * dai / 90) + 1)
        vung = vung[tren:duoi, trai:phai]
        if 2 <= abs(goc) <= 12:
            tam = (x - trai, y - tren)
            bien_doi = cv2.getRotationMatrix2D(tam, goc, 1.0)
            h, w = vung.shape[:2]
            vung = cv2.warpAffine(vung, bien_doi, (w, h), borderMode=cv2.BORDER_REPLICATE)

    xam = cv2.cvtColor(vung, cv2.COLOR_BGR2GRAY)
    ti_le = min(1.0, canh_dai / max(xam.shape[:2]))
    if ti_le < 1.0:
        xam = cv2.resize(xam, (max(1, round(xam.shape[1] * ti_le)),
                               max(1, round(xam.shape[0] * ti_le))), interpolation=cv2.INTER_AREA)
    if dong is not None:
        xam = cv2.createCLAHE(clipLimit=1.6, tileGridSize=(6, 3)).apply(xam)
    return cv2.cvtColor(xam, cv2.COLOR_GRAY2BGR)


def loai_cua_nhan(nhan: str) -> str:
    return ODO_TONG if nhan == "ODO" else TRIP


def khoang_cach_nhan(ky_tu, nhan) -> float | None:
    xs, ys = zip(*ky_tu["box"])
    nx, ny = zip(*nhan["box"])
    cao = max(max(ys) - min(ys), max(ny) - min(ny), 1.0)
    lech_doc = abs((max(ys) + min(ys)) - (max(ny) + min(ny))) / (2 * cao)
    lech_ngang = max(min(xs) - max(nx), min(nx) - max(xs), 0.0) / cao
    if lech_doc > 1.6 or lech_ngang > 4.5:
        return None
    return lech_doc + 0.5 * lech_ngang


def trich_xuat_odo_v2(cac_hop) -> tuple[set[str], list[UngVienOdo]]:
    cac_nhan = []
    cac_so = []
    for hop in cac_hop:
        chuoi = hop["text"].upper().strip()
        chuoi = re.sub(r"\bTRIP(?=[AB]\b)", "TRIP ", chuoi)
        mau_lien = MAU_SO_CO_NHAN.fullmatch(chuoi)
        nhan = MAU_NHAN.fullmatch(chuoi) or mau_lien
        if nhan:
            cac_nhan.append((loai_cua_nhan(nhan["nhan"]), hop))
        mau = mau_lien or MAU_SO.fullmatch(chuoi)
        if mau:
            cac_so.append((mau, mau_lien is not None, hop))

    loai_nhan = {loai for loai, _ in cac_nhan}
    ung_vien = []
    for mau, cung_hop, hop in cac_so:
        so = mau["chi_so"].replace(" ", "").replace(",", ".")
        phan_nguyen, co_phan_le, phan_le = so.partition(".")
        if len(phan_nguyen) > 7 or len(phan_le) > 3:
            continue
        don_vi = "km" if mau["don_vi"] else None
        loai = KHONG_RO
        diem = hop["confidence"]
        if cung_hop:
            loai = loai_cua_nhan(mau["nhan"])
        else:
            gan_nhat = {}
            for loai_gan, hop_nhan in cac_nhan:
                cach = khoang_cach_nhan(hop, hop_nhan)
                if cach is not None and (loai_gan not in gan_nhat or cach < gan_nhat[loai_gan][0]):
                    gan_nhat[loai_gan] = (cach, hop_nhan["confidence"])
            xep_hang = sorted(gan_nhat, key=lambda k: gan_nhat[k][0])
            if xep_hang and (len(xep_hang) == 1 or gan_nhat[xep_hang[1]][0] - gan_nhat[xep_hang[0]][0] >= 0.5):
                loai = xep_hang[0]
                diem = min(diem, gan_nhat[loai][1])
        if loai == KHONG_RO and not don_vi:
            continue
        if loai == ODO_TONG and (co_phan_le or (not don_vi and not cung_hop and len(phan_nguyen) < 3)):
            continue
        if loai == TRIP and not don_vi and not cung_hop and not co_phan_le and len(phan_nguyen) < 3:
            continue
        ung_vien.append(UngVienOdo(loai, format(Decimal(so).normalize(), "f"), don_vi, diem))
    return loai_nhan, ung_vien


def tong_hop_odo(cac_luot) -> dict:
    cac_gia_tri = {}
    for _, cac_ung_vien in cac_luot:
        for muc in cac_ung_vien:
            khoa = (muc.loai_chi_so, Decimal(muc.chi_so))
            truoc = cac_gia_tri.get(khoa)
            if truoc is None or (muc.don_vi is not None, muc.do_tin_cay) > (
                truoc.don_vi is not None, truoc.do_tin_cay
            ):
                cac_gia_tri[khoa] = muc

    ung_vien = list(cac_gia_tri.values())
    odo = [muc for muc in ung_vien if muc.loai_chi_so == ODO_TONG]
    trip = [muc for muc in ung_vien if muc.loai_chi_so == TRIP]
    loai_tung_luot = [loai for loai, _ in cac_luot]
    mau_thuan = len(odo) > 1 or len(trip) > 1 or ({ODO_TONG} in loai_tung_luot and {TRIP} in loai_tung_luot)
    chi_so_odo = odo[0] if len(odo) == 1 and not mau_thuan else None
    chi_so_trip = trip[0] if len(trip) == 1 and not mau_thuan else None
    if mau_thuan:
        trang_thai, ma_ly_do = "MAU_THUAN", "CHI_SO_KHAC_NHAU"
    elif chi_so_odo is not None:
        trang_thai, ma_ly_do = "CAN_XAC_NHAN", "DOI_CHIEU_ODO_TONG"
    elif trip or any(loai == {TRIP} for loai in loai_tung_luot):
        trang_thai, ma_ly_do = "KHONG_DOC_DUOC", "CHI_CO_TRIP"
    elif ung_vien:
        trang_thai, ma_ly_do = "CAN_XAC_NHAN", "CHUA_XAC_DINH_LOAI_CHI_SO"
    else:
        trang_thai, ma_ly_do = "KHONG_DOC_DUOC", "KHONG_TIM_THAY_CHI_SO"

    chi_so = chi_so_odo or chi_so_trip
    loai = KHONG_RO
    if chi_so:
        loai = chi_so.loai_chi_so
    elif ma_ly_do == "CHI_CO_TRIP":
        loai = TRIP
    elif not mau_thuan and {ODO_TONG} in loai_tung_luot and not trip:
        loai = ODO_TONG
    return {
        "trang_thai": trang_thai,
        "ma_ly_do": ma_ly_do,
        "truong_nghi_ngo": [] if ma_ly_do == "CHI_CO_TRIP" else ["odo_tong"],
        "du_lieu": {
            "loai_chi_so": loai,
            "odo_tong": int(Decimal(chi_so_odo.chi_so)) if chi_so_odo else None,
            "quang_duong_chuyen": Decimal(chi_so_trip.chi_so) if chi_so_trip else None,
            "don_vi": chi_so.don_vi if chi_so else None,
            "ung_vien": [
                {
                    "loai_chi_so": muc.loai_chi_so,
                    "chi_so": format(Decimal(muc.chi_so), "f"),
                    "don_vi": muc.don_vi,
                    "do_tin_cay": muc.do_tin_cay,
                }
                for muc in ung_vien
            ],
        },
    }
