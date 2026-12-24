import asyncio
import logging
import os
from contextlib import asynccontextmanager, suppress
from decimal import Decimal
from io import BytesIO
from threading import Event, Lock
from time import perf_counter
from typing import Literal
from uuid import UUID, uuid4

import cv2
import numpy as np
from fastapi import FastAPI, File, HTTPException, Request, Response, UploadFile
from fastapi.exceptions import RequestValidationError
from fastapi.responses import JSONResponse
from PIL import Image, ImageOps
from pydantic import BaseModel, Field
from starlette.exceptions import HTTPException as StarletteHTTPException
from starlette.concurrency import run_in_threadpool

from doc_odo import KHONG_RO, MAU_SO, MAU_SO_CO_NHAN, ODO_TONG, cat_vung_chi_so, chuan_bi_vung_odo, tong_hop_odo, trich_xuat_odo_v2
from doc_xang import doc_nhien_lieu


GIOI_HAN_ANH_BYTE = 10 * 1024 * 1024
GIOI_HAN_DIEM_ANH = 25_000_000
DINH_DANG_ANH = {"JPEG": "image/jpeg", "PNG": "image/png"}
MODEL_DET_ODO = "PP-OCRv5_server_det"
MODEL_REC_ODO = "en_PP-OCRv5_mobile_rec"
MODEL_DET_XANG = "PP-OCRv5_mobile_det"
KHOA_NHAN_DIEN = Lock()
KHOA_NHAN_DIEN_XANG = Lock()
LOGGER = logging.getLogger(__name__)
HEADER_NGAN_SACH_ODO = "X-AoDA-Ocr-Budget-Ms"
HEADER_SO_LUOT_ODO = "X-AoDA-Ocr-Passes"
UOC_LUONG_LUOT_ODO_GIAY = 5.0
CANH_DAI_VUNG_ODO = 768


class MocBatDauOdo:
    def __init__(self, app):
        self.app = app

    async def __call__(self, scope, receive, send):
        if scope["type"] == "http" and scope["method"] == "POST" and scope["path"] == "/doc-odo":
            scope.setdefault("state", {})["bat_dau_odo"] = perf_counter()
        if scope["type"] == "http" and scope["method"] == "POST" and scope["path"] == "/doc-hoa-don":
            scope.setdefault("state", {})["bat_dau_nhien_lieu"] = perf_counter()
        await self.app(scope, receive, send)


class KetQuaCoBan(BaseModel):
    phien_ban: str = "1"
    ma_truy_vet: UUID
    mo_phong: bool = False


class TrangThaiDichVu(KetQuaCoBan):
    trang_thai: str
    san_sang_model: bool


class UngVienOdoDto(BaseModel):
    loai_chi_so: str
    chi_so: str
    don_vi: str | None
    do_tin_cay: float


class DuLieuOdo(BaseModel):
    loai_chi_so: str
    odo_tong: int | None
    quang_duong_chuyen: Decimal | None
    don_vi: str | None
    ung_vien: list[UngVienOdoDto]


class KetQuaOdo(KetQuaCoBan):
    trang_thai: str
    ma_ly_do: str
    truong_nghi_ngo: list[str]
    thoi_gian_ms: int
    du_lieu: DuLieuOdo


class UngVienDienTu(BaseModel):
    so_lit: Decimal | None = None
    don_gia: int | None = None
    chuoi_thanh_tien: str | None = None
    thanh_tien_doc: int | None = None
    thanh_tien_tinh: Decimal | None = None
    he_so_gia_dinh: int | None = None
    sai_lech_phan_tram: Decimal | None = None
    khop_so_lieu: bool | None = None
    cach_doc_so_lit: str | None = None


class PhieuCongDon(BaseModel):
    chi_so: str
    so_phieu: int


class DuLieuXang(UngVienDienTu):
    loai_anh: str
    can_xac_nhan: bool
    chi_so_cong_don: str | None = None
    so_phieu: int | None = None
    tong_phuong_phap: int | None = None
    dong_thuan_phan_tram: float | None = None
    ung_vien_chi_so: list[PhieuCongDon] = Field(default_factory=list)
    ung_vien_dien_tu: list[UngVienDienTu] = Field(default_factory=list)


class KetQuaXang(KetQuaCoBan):
    trang_thai: str
    ma_ly_do: str
    thoi_gian_ms: int
    du_lieu: DuLieuXang


class PhanHoiLoi(KetQuaCoBan):
    ma_loi: str
    loi: str


def doc_anh_ocr(mo_hinh, anh):
    cac_hop = []
    for ket_qua in mo_hinh.predict(anh):
        for text, score, poly in zip(ket_qua["rec_texts"], ket_qua["rec_scores"], ket_qua["rec_polys"]):
            if len(poly) >= 4:
                cac_hop.append({"text": str(text), "confidence": float(score), "box": np.asarray(poly).tolist()})
    return cac_hop


def nap_paddle_ocr(model_det, duong_dan_det, duong_dan_rec, so_luong_cpu):
    from paddleocr import PaddleOCR

    ocr = PaddleOCR(
        text_detection_model_name=model_det,
        text_detection_model_dir=duong_dan_det,
        text_recognition_model_name=MODEL_REC_ODO,
        text_recognition_model_dir=duong_dan_rec,
        device="cpu",
        cpu_threads=so_luong_cpu,
        text_det_limit_side_len=960,
        text_det_limit_type="max",
        use_doc_orientation_classify=False,
        use_doc_unwarping=False,
        use_textline_orientation=False,
        enable_mkldnn=os.getenv("OCR_PADDLE_MKLDNN") == "1",
    )
    doc_anh_ocr(ocr, np.zeros((320, 480, 3), dtype=np.uint8))
    return ocr


@asynccontextmanager
async def khoi_dong(ung_dung: FastAPI):
    ung_dung.state.ocr_odo = None
    ung_dung.state.ocr_xang = None
    cv2.setNumThreads(1)
    try:
        ung_dung.state.ocr_odo = nap_paddle_ocr(
            MODEL_DET_ODO, os.getenv("OCR_ODO_DET_MODEL_DIR"), os.getenv("OCR_ODO_REC_MODEL_DIR"), 4,
        )
    except Exception:
        LOGGER.exception("Không nạp được mô hình OCR ODO")
    try:
        ung_dung.state.ocr_xang = nap_paddle_ocr(
            MODEL_DET_XANG,
            os.getenv("OCR_XANG_DET_MODEL_DIR"),
            os.getenv("OCR_XANG_REC_MODEL_DIR") or os.getenv("OCR_ODO_REC_MODEL_DIR"),
            2,
        )
    except Exception:
        LOGGER.exception("Không nạp được mô hình OCR nhiên liệu")
    yield


app = FastAPI(title="AoDA OCR ODO và nhiên liệu", version="1", lifespan=khoi_dong)
app.add_middleware(MocBatDauOdo)


def loi_http(status_code: int, ma_loi: str, loi: str) -> HTTPException:
    return HTTPException(status_code, detail={"ma_loi": ma_loi, "loi": loi})


def phan_hoi_loi(status_code: int, ma_loi: str, loi: str, headers=None) -> JSONResponse:
    noi_dung = PhanHoiLoi(ma_truy_vet=uuid4(), ma_loi=ma_loi, loi=loi)
    return JSONResponse(status_code=status_code, content=noi_dung.model_dump(mode="json"), headers=headers)


@app.exception_handler(StarletteHTTPException)
async def xu_ly_loi_http(_: Request, loi: StarletteHTTPException) -> JSONResponse:
    if isinstance(loi.detail, dict):
        return phan_hoi_loi(loi.status_code, loi.detail["ma_loi"], loi.detail["loi"], loi.headers)
    if loi.status_code == 400:
        return phan_hoi_loi(400, "MULTIPART_KHONG_HOP_LE", "Không đọc được biểu mẫu tải ảnh")
    return phan_hoi_loi(loi.status_code, "LOI_HTTP", str(loi.detail), loi.headers)


@app.exception_handler(RequestValidationError)
async def xu_ly_loi_du_lieu(_: Request, loi: RequestValidationError) -> JSONResponse:
    if any(tuple(muc["loc"]) == ("body", "anh") for muc in loi.errors()):
        return phan_hoi_loi(400, "CHUA_CO_ANH", "Vui lòng gửi tệp qua trường anh")
    return phan_hoi_loi(422, "DU_LIEU_KHONG_HOP_LE", "Dữ liệu gửi lên không hợp lệ")


def doc_anh_tu_tep(tep: UploadFile):
    du_lieu = tep.file.read(GIOI_HAN_ANH_BYTE + 1)
    if not du_lieu:
        raise loi_http(400, "CHUA_CO_ANH", "Tệp ảnh trống")
    if len(du_lieu) > GIOI_HAN_ANH_BYTE:
        raise loi_http(413, "ANH_QUA_LON", "Ảnh vượt giới hạn 10 MiB")
    if tep.content_type not in DINH_DANG_ANH.values():
        raise loi_http(415, "DINH_DANG_KHONG_HO_TRO", "Chỉ nhận ảnh JPEG hoặc PNG với đúng kiểu nội dung")
    try:
        with Image.open(BytesIO(du_lieu)) as hinh:
            if DINH_DANG_ANH.get(hinh.format) != tep.content_type:
                raise loi_http(415, "DINH_DANG_KHONG_HO_TRO", "Nội dung ảnh không khớp với kiểu khai báo")
            if hinh.width * hinh.height > GIOI_HAN_DIEM_ANH:
                raise loi_http(413, "ANH_QUA_NHIEU_DIEM_ANH", "Ảnh vượt giới hạn 25 triệu điểm ảnh")
            rgb = np.asarray(ImageOps.exif_transpose(hinh).convert("RGB"))
            return cv2.cvtColor(rgb, cv2.COLOR_RGB2BGR)
    except Image.DecompressionBombError:
        raise loi_http(413, "ANH_QUA_NHIEU_DIEM_ANH", "Ảnh vượt giới hạn 25 triệu điểm ảnh") from None
    except (OSError, SyntaxError, ValueError):
        raise loi_http(400, "ANH_KHONG_HOP_LE", "Không giải mã được ảnh") from None


@app.get("/trang-thai")
def trang_thai(yeu_cau: Request, phan_hoi: Response, loai: Literal["odo", "xang"] = "odo") -> TrangThaiDichVu:
    san_sang = getattr(yeu_cau.app.state, f"ocr_{loai}", None) is not None
    if not san_sang:
        phan_hoi.status_code = 503
    return TrangThaiDichVu(
        ma_truy_vet=uuid4(), trang_thai="OK" if san_sang else "CHUA_SAN_SANG", san_sang_model=san_sang,
    )


def gioi_han_vung_odo(vung):
    canh_dai = max(vung.shape[:2])
    if canh_dai <= CANH_DAI_VUNG_ODO:
        return vung
    ti_le = CANH_DAI_VUNG_ODO / canh_dai
    cao, rong = vung.shape[:2]
    return cv2.resize(vung, (max(1, round(rong * ti_le)), max(1, round(cao * ti_le))),
                      interpolation=cv2.INTER_AREA)


def chuan_hoa_hop_odo(cac_hop):
    cac_hop = [
        {**hop, "text": "ODO"} if hop["text"].strip().upper() == "0DO" else hop
        for hop in cac_hop
    ]
    cac_so = []
    cac_don_vi = []
    for vi_tri, hop in enumerate(cac_hop):
        chuoi = hop["text"].strip().upper()
        if chuoi in ("KM", "K M"):
            cac_don_vi.append(hop)
        elif (mau := MAU_SO.fullmatch(chuoi) or MAU_SO_CO_NHAN.fullmatch(chuoi)) and not mau["don_vi"]:
            cac_so.append((vi_tri, hop))

    cac_ghep = {}
    for don_vi in cac_don_vi:
        xs, ys = zip(*don_vi["box"])
        x_don_vi, y_don_vi = min(xs), (min(ys) + max(ys)) / 2
        cung_dong = []
        for vi_tri, so in cac_so:
            xs_so, ys_so = zip(*so["box"])
            cao = max(max(ys_so) - min(ys_so), 1)
            y_so = (min(ys_so) + max(ys_so)) / 2
            if abs(y_don_vi - y_so) <= 0.55 * cao and -0.15 * cao <= x_don_vi - max(xs_so) <= 1.25 * cao:
                cung_dong.append(vi_tri)
        if len(cung_dong) == 1:
            cac_ghep.setdefault(cung_dong[0], []).append(don_vi)

    return [
        {**hop, "text": hop["text"] + " KM", "confidence": min(hop["confidence"], cac_ghep[vi_tri][0]["confidence"])}
        if len(cac_ghep.get(vi_tri, ())) == 1 else hop
        for vi_tri, hop in enumerate(cac_hop)
    ]


def dien_tich_paddle(anh):
    cao, rong = anh.shape[:2]
    he_so = min(1.0, 960 / max(cao, rong))
    return cao * rong * he_so ** 2


def doc_luot_odo(ocr, anh):
    cac_hop = chuan_hoa_hop_odo(doc_anh_ocr(ocr, anh))
    nhan, ung_vien = trich_xuat_odo_v2(cac_hop)
    if nhan != {ODO_TONG} or not ung_vien:
        return (nhan, ung_vien), False
    for hop in cac_hop:
        chuoi = hop["text"].strip().upper()
        mau = MAU_SO.fullmatch(chuoi) or MAU_SO_CO_NHAN.fullmatch(chuoi)
        if not mau:
            continue
        gia_tri = Decimal(mau["chi_so"].replace(" ", "").replace(",", "."))
        if not any(m.loai_chi_so == ODO_TONG and Decimal(m.chi_so) == gia_tri for m in ung_vien):
            continue
        xs, ys = zip(*hop["box"])
        cao = max(ys) - min(ys)
        if cao < 8 or max(xs) - min(xs) < cao:
            continue
        vung = anh[max(0, int(min(ys) - cao * 0.2)):int(max(ys) + cao * 0.2),
                   max(0, int(min(xs))):int(max(xs))]
        if not vung.size:
            continue
        cot_loa = np.mean(np.min(vung, axis=2) >= 235, axis=0) >= 0.90
        rong = max(3, round(cao * 0.1))
        if len(cot_loa) >= rong and np.any(np.convolve(cot_loa, np.ones(rong), "valid") == rong):
            return (nhan, []), True
    return (nhan, ung_vien), False


def nhan_dien_odo(anh, ocr, han_gio, ngat_ket_noi):
    def con_thoi_gian(uoc_luong=0):
        return not ngat_ket_noi.is_set() and (han_gio is None or perf_counter() + uoc_luong < han_gio)

    if not con_thoi_gian(UOC_LUONG_LUOT_ODO_GIAY):
        return [], True
    hinh = doc_anh_tu_tep(anh)
    if not con_thoi_gian(UOC_LUONG_LUOT_ODO_GIAY):
        return [], True
    if not KHOA_NHAN_DIEN.acquire(blocking=False):
        raise loi_http(503, "DICH_VU_DANG_BAN", "Dịch vụ đang xử lý ảnh khác")
    try:
        if han_gio is not None:
            anh_ocr = chuan_bi_vung_odo(hinh, CANH_DAI_VUNG_ODO)
            co_vung_cat = True
        else:
            vung = cat_vung_chi_so(hinh)
            co_vung_cat = bool(vung.size)
            anh_ocr = cv2.cvtColor(cv2.cvtColor(vung, cv2.COLOR_BGR2GRAY),
                                   cv2.COLOR_GRAY2BGR) if co_vung_cat else hinh
        if not con_thoi_gian(UOC_LUONG_LUOT_ODO_GIAY):
            return [], True
        bat_dau_luot = perf_counter()
        luot_dau, bi_loa = doc_luot_odo(ocr, anh_ocr)
        thoi_gian_luot = perf_counter() - bat_dau_luot
        cac_luot = [luot_dau]
        if bi_loa:
            return cac_luot, not con_thoi_gian()
        ung_vien_co_nhan = [muc for muc in luot_dau[1] if muc.loai_chi_so != KHONG_RO]
        can_doc_them = len(ung_vien_co_nhan) != 1 or any(
            muc.do_tin_cay < 0.75 or muc.don_vi is None for muc in ung_vien_co_nhan
        )
        if co_vung_cat and can_doc_them:
            anh_bo_sung = hinh
            if han_gio is not None:
                if not con_thoi_gian(UOC_LUONG_LUOT_ODO_GIAY):
                    return cac_luot, True
                cao, rong = hinh.shape[:2]
                if rong >= cao:
                    anh_bo_sung = hinh[int(cao * 0.37):int(cao * 0.84), :]
                anh_bo_sung = gioi_han_vung_odo(anh_bo_sung)
            uoc_luong = max(UOC_LUONG_LUOT_ODO_GIAY, thoi_gian_luot *
                           max(2.0, dien_tich_paddle(anh_bo_sung) / dien_tich_paddle(anh_ocr)))
            if not con_thoi_gian(uoc_luong):
                return cac_luot, True
            luot_sau, bi_loa = doc_luot_odo(ocr, anh_bo_sung)
            if bi_loa:
                return [luot_sau], not con_thoi_gian()
            cac_luot.append(luot_sau)
        return cac_luot, not con_thoi_gian()
    except Exception:
        LOGGER.exception("OCR ODO thất bại")
        raise loi_http(503, "LOI_NHAN_DIEN", "Dịch vụ chưa hoàn tất nhận diện ảnh") from None
    finally:
        KHOA_NHAN_DIEN.release()


async def doi_ngat_ket_noi(yeu_cau, ngat_ket_noi):
    while True:
        if (await yeu_cau.receive())["type"] == "http.disconnect":
            ngat_ket_noi.set()
            return


@app.post(
    "/doc-odo",
    responses={ma: {"model": PhanHoiLoi} for ma in (400, 413, 415, 422, 503)},
)
async def doc_odo(yeu_cau: Request, phan_hoi: Response, anh: UploadFile = File(...)) -> KetQuaOdo:
    bat_dau = yeu_cau.state.bat_dau_odo
    header = yeu_cau.headers.get(HEADER_NGAN_SACH_ODO)
    ngan_sach_ms = None
    if header is not None:
        if len(header) > 9 or not header.isascii() or not header.isdecimal() or int(header) <= 0:
            raise loi_http(400, "NGAN_SACH_KHONG_HOP_LE", "Ngân sách OCR phải là số mili giây dương")
        ngan_sach_ms = min(int(header), 31_000)
    han_gio = bat_dau + ngan_sach_ms / 1000 if ngan_sach_ms is not None else None
    ocr = getattr(yeu_cau.app.state, "ocr_odo", None)
    if ocr is None:
        raise loi_http(503, "DICH_VU_CHUA_SAN_SANG", "Mô hình OCR ODO chưa sẵn sàng")
    ngat_ket_noi = Event()
    theo_doi = asyncio.create_task(doi_ngat_ket_noi(yeu_cau, ngat_ket_noi))
    try:
        cac_luot, het_ngan_sach = await run_in_threadpool(nhan_dien_odo, anh, ocr, han_gio, ngat_ket_noi)
    except asyncio.CancelledError:
        ngat_ket_noi.set()
        raise
    finally:
        theo_doi.cancel()
        with suppress(asyncio.CancelledError):
            await theo_doi

    ket_qua = tong_hop_odo(cac_luot)
    if ket_qua["trang_thai"] == "KHONG_DOC_DUOC" and ket_qua["du_lieu"]["loai_chi_so"] == ODO_TONG:
        ket_qua.update(trang_thai="CAN_XAC_NHAN", ma_ly_do="CHUA_DOC_RO_ODO_TONG")
    if het_ngan_sach and ket_qua["ma_ly_do"] != "CHI_CO_TRIP" and ket_qua["trang_thai"] != "MAU_THUAN":
        ket_qua["ma_ly_do"] = "HET_NGAN_SACH"
    thoi_gian_ms = int((perf_counter() - bat_dau) * 1000)
    ma_truy_vet = uuid4()
    phan_hoi.headers[HEADER_SO_LUOT_ODO] = str(len(cac_luot))
    LOGGER.info(
        "OCR ODO ma_truy_vet=%s ngan_sach_ms=%s xu_ly_ms=%s so_luot=%s het_ngan_sach=%s mat_ket_noi=%s",
        ma_truy_vet, ngan_sach_ms, thoi_gian_ms, len(cac_luot), het_ngan_sach, ngat_ket_noi.is_set(),
    )
    return KetQuaOdo(
        ma_truy_vet=ma_truy_vet, thoi_gian_ms=thoi_gian_ms, **ket_qua,
    )


class HetNganSachNhienLieu(Exception):
    pass


def nhan_dien_nhien_lieu(anh, ocr, han_gio, ngat_ket_noi):
    so_luot = 0
    uoc_luong = 2.0

    def kiem_tra_ngan_sach(thoi_gian=0):
        if ngat_ket_noi.is_set() or (han_gio is not None and perf_counter() + thoi_gian >= han_gio):
            raise HetNganSachNhienLieu()

    def goi_paddle(vung):
        nonlocal so_luot, uoc_luong
        kiem_tra_ngan_sach(uoc_luong)
        dau_vao = vung
        cao, rong = vung.shape[:2]
        if han_gio is not None and max(cao, rong) > 640:
            ti_le = 640 / max(cao, rong)
            dau_vao = cv2.resize(vung, (max(1, round(rong * ti_le)), max(1, round(cao * ti_le))),
                                 interpolation=cv2.INTER_AREA)
        kiem_tra_ngan_sach(uoc_luong)
        bat_dau = perf_counter()
        so_luot += 1
        cac_hop = doc_anh_ocr(ocr, dau_vao)
        uoc_luong = max(uoc_luong, (perf_counter() - bat_dau) * 1.25)
        if dau_vao is not vung:
            sx, sy = rong / dau_vao.shape[1], cao / dau_vao.shape[0]
            cac_hop = [{**hop, "box": [(x * sx, y * sy) for x, y in hop["box"]]} for hop in cac_hop]
        return cac_hop

    hinh = doc_anh_tu_tep(anh)
    if not KHOA_NHAN_DIEN_XANG.acquire(blocking=False):
        raise loi_http(503, "DICH_VU_DANG_BAN", "Dịch vụ đang xử lý ảnh nhiên liệu khác")
    try:
        ket_qua = doc_nhien_lieu(hinh, goi_paddle)
        kiem_tra_ngan_sach()
        return ket_qua, so_luot
    except HetNganSachNhienLieu:
        return {
            "trang_thai": "KHONG_DOC_DUOC",
            "ma_ly_do": "HET_NGAN_SACH",
            "du_lieu": {"loai_anh": "KHONG_RO", "can_xac_nhan": True},
        }, so_luot
    except Exception:
        LOGGER.exception("OCR nhiên liệu thất bại")
        raise loi_http(503, "LOI_NHAN_DIEN", "Dịch vụ chưa hoàn tất nhận diện ảnh") from None
    finally:
        KHOA_NHAN_DIEN_XANG.release()


@app.post(
    "/doc-hoa-don",
    responses={ma: {"model": PhanHoiLoi} for ma in (400, 413, 415, 422, 503)},
)
async def doc_hoa_don(yeu_cau: Request, phan_hoi: Response, anh: UploadFile = File(...)) -> KetQuaXang:
    bat_dau = yeu_cau.state.bat_dau_nhien_lieu
    header = yeu_cau.headers.get(HEADER_NGAN_SACH_ODO)
    ngan_sach_ms = None
    if header is not None:
        if len(header) > 9 or not header.isascii() or not header.isdecimal() or int(header) <= 0:
            raise loi_http(400, "NGAN_SACH_KHONG_HOP_LE", "Ngân sách OCR phải là số mili giây dương")
        ngan_sach_ms = min(int(header), 31_000)
    han_gio = bat_dau + ngan_sach_ms / 1000 if ngan_sach_ms is not None else None
    ocr = getattr(yeu_cau.app.state, "ocr_xang", None)
    if ocr is None:
        await run_in_threadpool(doc_anh_tu_tep, anh)
        raise loi_http(503, "DICH_VU_CHUA_SAN_SANG", "Mô hình OCR nhiên liệu chưa sẵn sàng")

    ngat_ket_noi = Event()
    theo_doi = asyncio.create_task(doi_ngat_ket_noi(yeu_cau, ngat_ket_noi))
    try:
        ket_qua, so_luot = await run_in_threadpool(nhan_dien_nhien_lieu, anh, ocr, han_gio, ngat_ket_noi)
    except asyncio.CancelledError:
        ngat_ket_noi.set()
        raise
    finally:
        theo_doi.cancel()
        with suppress(asyncio.CancelledError):
            await theo_doi

    thoi_gian_ms = int((perf_counter() - bat_dau) * 1000)
    ma_truy_vet = uuid4()
    phan_hoi.headers[HEADER_SO_LUOT_ODO] = str(so_luot)
    LOGGER.info(
        "OCR nhiên liệu ma_truy_vet=%s ngan_sach_ms=%s xu_ly_ms=%s so_luot=%s ly_do=%s mat_ket_noi=%s",
        ma_truy_vet, ngan_sach_ms, thoi_gian_ms, so_luot, ket_qua["ma_ly_do"], ngat_ket_noi.is_set(),
    )
    return KetQuaXang(
        ma_truy_vet=ma_truy_vet, thoi_gian_ms=thoi_gian_ms, **ket_qua,
    )
