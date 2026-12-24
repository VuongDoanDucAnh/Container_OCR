import asyncio
import logging
import os
from contextlib import asynccontextmanager, suppress
from enum import Enum
from io import BytesIO
from pathlib import Path
from statistics import median
from threading import Event, Lock
from time import perf_counter
from uuid import UUID, uuid4

from fastapi import FastAPI, File, HTTPException, Request, UploadFile
from fastapi.exceptions import RequestValidationError
from fastapi.responses import JSONResponse
from PIL import Image
from PIL.Image import open as mo_anh
from pydantic import BaseModel
from starlette.concurrency import run_in_threadpool
from starlette.exceptions import HTTPException as StarletteHTTPException

from doc_ma_container import co_du_bang_chung, doc_cac_ma, ma_hop_le, tim_cum_ky_tu


GIOI_HAN_ANH_BYTE = 10 * 1024 * 1024
GIOI_HAN_DIEM_ANH = 25_000_000
KICH_THUOC_SUY_LUAN = 1280
KICH_THUOC_BO_SUNG = 1920
NGAN_SACH_SUY_LUAN_GIAY = 30
HEADER_NGAN_SACH = "X-AoDA-Ocr-Budget-Ms"
DINH_DANG_ANH = {"JPEG": "image/jpeg", "PNG": "image/png"}
MO_PHONG = os.getenv("OCR_CONTAINER_MODE") != "real"
DUONG_DAN_MODEL_MAC_DINH = Path(__file__).resolve().parent / "models" / "best.pt"
KHOA_NHAN_DIEN = Lock()
LOGGER = logging.getLogger("uvicorn.error").getChild(__name__)


class NganSachSuyLuan:
    def __init__(self, han_gio, ngat_ket_noi=None):
        self.han_gio = han_gio
        self.ngat_ket_noi = ngat_ket_noi if ngat_ket_noi is not None else Event()
        self.da_cat_bot = False
        self.so_luot = 0

    def cho_phep(self, uoc_luong_giay=0):
        if self.ngat_ket_noi.is_set() or perf_counter() + uoc_luong_giay >= self.han_gio:
            self.da_cat_bot = True
            return False
        return True


class MocBatDauYeuCau:
    def __init__(self, app):
        self.app = app

    async def __call__(self, scope, receive, send):
        if scope["type"] == "http" and scope["method"] == "POST":
            scope.setdefault("state", {})["bat_dau_ocr"] = perf_counter()
        await self.app(scope, receive, send)


def suy_luan(mo_hinh, anh, kich_thuoc=KICH_THUOC_SUY_LUAN):
    return mo_hinh.predict(
        anh, device="cpu", imgsz=kich_thuoc, conf=0.25, save=False, verbose=False
    )[0]


@asynccontextmanager
async def khoi_dong(ung_dung: FastAPI):
    ung_dung.state.mo_hinh = None
    if not MO_PHONG:
        try:
            duong_dan = Path(os.getenv("OCR_CONTAINER_MODEL_PATH", str(DUONG_DAN_MODEL_MAC_DINH)))
            if not duong_dan.is_file() or duong_dan.suffix.lower() != ".pt":
                raise FileNotFoundError("Không tìm thấy tệp checkpoint .pt đã cấu hình")

            import cv2
            import numpy as np
            import torch
            from ultralytics import YOLO

            torch.set_num_threads(min(4, os.cpu_count() or 1))
            cv2.setNumThreads(1)
            mo_hinh = YOLO(str(duong_dan), task="detect")
            mo_hinh.to("cpu")
            if not set("0123456789").issubset(mo_hinh.names.values()):
                raise ValueError("Checkpoint thiếu các lớp chữ số container")
            suy_luan(mo_hinh, np.zeros((1280, 960, 3), dtype=np.uint8))
            ung_dung.state.mo_hinh = mo_hinh
        except Exception:
            LOGGER.exception("Không nạp được mô hình OCR container")
    yield


app = FastAPI(title="AoDA OCR Container", version="1", lifespan=khoi_dong)
app.add_middleware(MocBatDauYeuCau)


class TrangThai(str, Enum):
    DOC_DUOC = "DOC_DUOC"
    CAN_XAC_NHAN = "CAN_XAC_NHAN"
    MAU_THUAN = "MAU_THUAN"
    KHONG_DOC_DUOC = "KHONG_DOC_DUOC"


class KichBan(str, Enum):
    DOC_DUOC = TrangThai.DOC_DUOC.value
    CAN_XAC_NHAN = TrangThai.CAN_XAC_NHAN.value
    MAU_THUAN = TrangThai.MAU_THUAN.value
    KHONG_DOC_DUOC = TrangThai.KHONG_DOC_DUOC.value
    DICH_VU_CHUA_SAN_SANG = "DICH_VU_CHUA_SAN_SANG"


class KetQuaCoBan(BaseModel):
    phien_ban: str = "1"
    mo_phong: bool = MO_PHONG
    ma_truy_vet: UUID


class TrangThaiDichVu(KetQuaCoBan):
    trang_thai: str = "OK"
    san_sang_mo_phong: bool = True
    san_sang_model: bool = False


class DuLieuContainer(BaseModel):
    ma_container: str | None = None
    checksum_hop_le: bool | None = None
    cach_doc: str = "DU_LIEU_MO_PHONG"
    ung_vien: list[str]


class KetQuaContainer(KetQuaCoBan):
    trang_thai: TrangThai
    ma_ly_do: str | None = None
    truong_nghi_ngo: list[str]
    thoi_gian_ms: int
    du_lieu: DuLieuContainer


class PhanHoiLoi(KetQuaCoBan):
    ma_loi: str
    loi: str


KET_QUA_MO_PHONG = {
    TrangThai.DOC_DUOC: (None, "ZZZU1234564", True, [], []),
    TrangThai.CAN_XAC_NHAN: (
        "KY_TU_KHONG_RO", "ZZZU1234564", True, ["ma_container"], ["ZZZU1234564"]
    ),
    TrangThai.MAU_THUAN: (
        "NHIEU_UNG_VIEN", None, None, ["ma_container"], ["ZMMU1234568", "ZMWU1234568"]
    ),
    TrangThai.KHONG_DOC_DUOC: ("KHONG_TIM_THAY_MA", None, None, [], []),
}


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
    return phan_hoi_loi(422, "KICH_BAN_KHONG_HOP_LE", "Kịch bản mô phỏng không hợp lệ")


def kiem_tra_dinh_dang(du_lieu: bytes, kieu_gui: str | None) -> None:
    try:
        with mo_anh(BytesIO(du_lieu)) as hinh:
            kieu_anh = DINH_DANG_ANH.get(hinh.format)
            if kieu_anh is None or kieu_anh != kieu_gui:
                raise loi_http(415, "DINH_DANG_KHONG_HO_TRO", "Chỉ nhận ảnh JPEG hoặc PNG với đúng kiểu nội dung")
            if hinh.width * hinh.height > GIOI_HAN_DIEM_ANH:
                raise loi_http(413, "ANH_QUA_NHIEU_DIEM_ANH", "Ảnh vượt giới hạn 25 triệu điểm ảnh")
            hinh.verify()
        with mo_anh(BytesIO(du_lieu)) as hinh:
            hinh.load()
    except Image.DecompressionBombError:
        raise loi_http(413, "ANH_QUA_NHIEU_DIEM_ANH", "Ảnh vượt giới hạn 25 triệu điểm ảnh") from None
    except (OSError, SyntaxError, ValueError):
        raise loi_http(400, "ANH_KHONG_HOP_LE", "Không giải mã được ảnh") from None


def lay_khung_ky_tu(ket_qua):
    import cv2

    khung_chu = []
    hop_chu = []
    for (x, y, rong, cao), lop, diem in zip(
        ket_qua.boxes.xywh.tolist(), ket_qua.boxes.cls.tolist(), ket_qua.boxes.conf.tolist()
    ):
        ky_tu = ket_qua.names[int(lop)].upper()
        if len(ky_tu) == 1 and ky_tu in "ABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789" and rong > 0 and cao > 0:
            khung_chu.append({"c": ky_tu, "x": x, "y": y, "w": rong, "h": cao, "s": diem})
            hop_chu.append([x - rong / 2, y - cao / 2, rong, cao])
    if not khung_chu:
        return []
    vi_tri_giu = cv2.dnn.NMSBoxes(hop_chu, [k["s"] for k in khung_chu], 0.0, 0.5)
    return [khung_chu[i] for i in vi_tri_giu]


def gom_ung_vien(cac_ma, ung_vien, vung_cat=None):
    for muc in ung_vien:
        ma = muc["ma"]
        if not ma_hop_le(ma):
            continue
        truoc = cac_ma.get(ma)
        bang_chung = truoc["bang_chung"] if truoc is not None else set()
        if co_du_bang_chung(muc):
            bang_chung.add(vung_cat)
        khoa = (muc["cach"] == "doc_du_11", muc["diem"])
        if truoc is None or khoa > (truoc["cach"] == "doc_du_11", truoc["diem"]):
            cac_ma[ma] = dict(muc, bang_chung=bang_chung)


def can_doc_them(cac_ma):
    if not cac_ma:
        return True
    return len(cac_ma) == 1 and len(next(iter(cac_ma.values()))["bang_chung"]) < 2


def tinh_vung_cat(anh, khung, he_so=1.0):
    cao, rong = anh.shape[:2]
    if not khung:
        return (0, 0, rong, max(1, int(cao * min(1.0, 0.55 * he_so))))
    rong_chu = median(k["w"] for k in khung)
    cao_chu = median(k["h"] for k in khung)
    return (
        max(0, int(min(k["x"] - k["w"] / 2 for k in khung) - 2 * rong_chu * he_so)),
        max(0, int(min(k["y"] - k["h"] / 2 for k in khung) - cao_chu * he_so)),
        min(rong, int(max(k["x"] + k["w"] / 2 for k in khung) + 4 * rong_chu * he_so) + 1),
        min(cao, int(max(k["y"] + k["h"] / 2 for k in khung) + cao_chu * he_so) + 1),
    )


def doc_vung_bo_sung(mo_hinh, anh, khung_ma, cac_ma, ngan_sach, uoc_luong_luot):
    if not can_doc_them(cac_ma) or not ngan_sach.cho_phep(uoc_luong_luot):
        return

    vung_cat = tinh_vung_cat(anh, khung_ma)
    x1, y1, x2, y2 = vung_cat
    vung = anh[y1:y2, x1:x2]
    if vung.size == 0 or vung.shape == anh.shape:
        return
    if not ngan_sach.cho_phep(uoc_luong_luot):
        return
    bat_dau = perf_counter()
    ngan_sach.so_luot += 1
    khung = lay_khung_ky_tu(suy_luan(mo_hinh, vung))
    cac_ung_vien = doc_cac_ma(khung)
    gom_ung_vien(cac_ma, cac_ung_vien, vung_cat)
    if not can_doc_them(cac_ma) or not ngan_sach.cho_phep():
        return

    cum = tim_cum_ky_tu(khung)
    if cum is None:
        return
    khung_cum = cum[1]
    cao_chu = median(k["h"] for k in khung_cum) * KICH_THUOC_SUY_LUAN / max(vung.shape[:2])
    kich_thuoc = KICH_THUOC_BO_SUNG if cao_chu < 40 else KICH_THUOC_SUY_LUAN
    if kich_thuoc == KICH_THUOC_SUY_LUAN and not cac_ung_vien and cum[0][0] < 8:
        return
    thoi_gian_luot = perf_counter() - bat_dau
    uoc_luong_tiep = thoi_gian_luot * 1.2 * (kich_thuoc / KICH_THUOC_SUY_LUAN) ** 2
    if not ngan_sach.cho_phep(uoc_luong_tiep):
        return

    khung_tren_anh_goc = [dict(k, x=k["x"] + x1, y=k["y"] + y1) for k in khung_cum]
    vung_moi = tinh_vung_cat(anh, khung_tren_anh_goc, he_so=1.8)
    trai, tren, phai, duoi = vung_moi
    vung_doc_lai = anh[tren:duoi, trai:phai]
    if vung_doc_lai.size == 0 or vung_doc_lai.shape == anh.shape:
        return
    if vung_moi == vung_cat and kich_thuoc == KICH_THUOC_SUY_LUAN:
        return
    chenh_khung = max(abs(a - b) for a, b in zip(vung_moi, vung_cat))
    nguon = vung_moi if chenh_khung >= 0.10 * min(vung.shape[:2]) else vung_cat
    if not ngan_sach.cho_phep(uoc_luong_tiep):
        return
    ngan_sach.so_luot += 1
    khung_moi = lay_khung_ky_tu(suy_luan(mo_hinh, vung_doc_lai, kich_thuoc))
    gom_ung_vien(cac_ma, doc_cac_ma(khung_moi), nguon)


def nhan_dien_bon_goc(du_lieu, mo_hinh, bat_dau, ngan_sach=None):
    import cv2
    import numpy as np

    if ngan_sach is None:
        ngan_sach = NganSachSuyLuan(bat_dau + NGAN_SACH_SUY_LUAN_GIAY)
    if not ngan_sach.cho_phep(1.0):
        return {}
    anh_goc = cv2.imdecode(np.frombuffer(du_lieu, dtype=np.uint8), cv2.IMREAD_COLOR)
    if anh_goc is None:
        raise loi_http(400, "ANH_KHONG_HOP_LE", "OpenCV không giải mã được ảnh")

    cac_goc = (None, cv2.ROTATE_90_CLOCKWISE, cv2.ROTATE_180, cv2.ROTATE_90_COUNTERCLOCKWISE)
    cac_ma = {}
    if not KHOA_NHAN_DIEN.acquire(blocking=False):
        raise loi_http(503, "DICH_VU_DANG_BAN", "Dịch vụ đang xử lý ảnh khác")
    try:
        goc_tot_nhat = None
        khung_ma = None
        khoa_tot_nhat = None
        uoc_luong_luot = 1.0
        for goc in cac_goc:
            if not ngan_sach.cho_phep(uoc_luong_luot):
                break
            anh = anh_goc if goc is None else cv2.rotate(anh_goc, goc)
            if not ngan_sach.cho_phep(uoc_luong_luot):
                break
            bat_dau_luot = perf_counter()
            ngan_sach.so_luot += 1
            khung = lay_khung_ky_tu(suy_luan(mo_hinh, anh))
            ung_vien = doc_cac_ma(khung)
            gom_ung_vien(cac_ma, ung_vien)
            uoc_luong_luot = max(uoc_luong_luot, (perf_counter() - bat_dau_luot) * 1.2)
            if ung_vien:
                muc = max(ung_vien, key=lambda u: (u["cach"] == "doc_du_11", u["diem"]))
                khoa = (2 if muc["cach"] == "doc_du_11" else 1, muc["diem"])
                cum = muc["khung"]
            else:
                vung_goi_y = tim_cum_ky_tu(khung)
                if vung_goi_y is None:
                    continue
                diem_cum, cum = vung_goi_y
                khoa = (0, *diem_cum)
            if khoa_tot_nhat is None or khoa > khoa_tot_nhat:
                khoa_tot_nhat, goc_tot_nhat, khung_ma = khoa, goc, cum

        if not ngan_sach.da_cat_bot and can_doc_them(cac_ma) and ngan_sach.cho_phep(uoc_luong_luot):
            anh_chon = anh_goc if goc_tot_nhat is None else cv2.rotate(anh_goc, goc_tot_nhat)
            doc_vung_bo_sung(mo_hinh, anh_chon, khung_ma, cac_ma, ngan_sach, uoc_luong_luot)
    except Exception:
        LOGGER.exception("Inference OCR container thất bại")
        raise loi_http(503, "LOI_NHAN_DIEN", "Dịch vụ chưa hoàn tất nhận diện ảnh") from None
    finally:
        KHOA_NHAN_DIEN.release()
        ngan_sach.cho_phep()
    return cac_ma


def tao_ket_qua_that(cac_ma, bat_dau, het_ngan_sach=False) -> KetQuaContainer:
    ung_vien = sorted(cac_ma)
    ma = None
    checksum = None
    cach_doc = "khong_doc_duoc"
    truong_nghi_ngo = []
    if not ung_vien:
        trang_thai = TrangThai.KHONG_DOC_DUOC
        ma_ly_do = "HET_NGAN_SACH" if het_ngan_sach else "KHONG_TIM_THAY_MA"
    elif len(ung_vien) > 1:
        trang_thai = TrangThai.MAU_THUAN
        ma_ly_do = "NHIEU_UNG_VIEN"
        cach_doc = "mau_thuan"
        truong_nghi_ngo = ["ma_container"]
    else:
        ma = ung_vien[0]
        checksum = True
        cach_doc = cac_ma[ma]["cach"]
        if not het_ngan_sach and cach_doc == "doc_du_11" and len(cac_ma[ma]["bang_chung"]) >= 2:
            trang_thai = TrangThai.DOC_DUOC
            ma_ly_do = None
        else:
            trang_thai = TrangThai.CAN_XAC_NHAN
            ma_ly_do = "HET_NGAN_SACH" if het_ngan_sach else "KY_TU_KHONG_RO"
            truong_nghi_ngo = ["ma_container"]
    return KetQuaContainer(
        ma_truy_vet=uuid4(),
        trang_thai=trang_thai,
        ma_ly_do=ma_ly_do,
        truong_nghi_ngo=truong_nghi_ngo,
        thoi_gian_ms=int((perf_counter() - bat_dau) * 1000),
        du_lieu=DuLieuContainer(ma_container=ma, checksum_hop_le=checksum, cach_doc=cach_doc, ung_vien=ung_vien),
    )


@app.get("/trang-thai")
def trang_thai(yeu_cau: Request) -> TrangThaiDichVu:
    san_sang = getattr(yeu_cau.app.state, "mo_hinh", None) is not None
    return TrangThaiDichVu(
        ma_truy_vet=uuid4(),
        trang_thai="OK" if MO_PHONG or san_sang else "CHUA_SAN_SANG",
        san_sang_mo_phong=MO_PHONG,
        san_sang_model=san_sang,
    )


async def doi_ngat_ket_noi(yeu_cau, ngat_ket_noi):
    while True:
        tin = await yeu_cau.receive()
        if tin["type"] == "http.disconnect":
            ngat_ket_noi.set()
            return


@app.post(
    "/doc-container",
    responses={
        400: {"model": PhanHoiLoi},
        413: {"model": PhanHoiLoi},
        415: {"model": PhanHoiLoi},
        422: {"model": PhanHoiLoi},
        503: {"model": PhanHoiLoi},
    },
)
async def doc_container(yeu_cau: Request, anh: UploadFile = File(...), kich_ban: KichBan = KichBan.DOC_DUOC) -> KetQuaContainer:
    bat_dau = yeu_cau.state.bat_dau_ocr
    du_lieu = await anh.read(GIOI_HAN_ANH_BYTE + 1)
    if not du_lieu:
        raise loi_http(400, "CHUA_CO_ANH", "Tệp ảnh trống")
    if len(du_lieu) > GIOI_HAN_ANH_BYTE:
        raise loi_http(413, "ANH_QUA_LON", "Ảnh vượt giới hạn 10 MiB")
    if anh.content_type not in DINH_DANG_ANH.values():
        raise loi_http(415, "DINH_DANG_KHONG_HO_TRO", "Chỉ nhận ảnh JPEG hoặc PNG với đúng kiểu nội dung")
    await run_in_threadpool(kiem_tra_dinh_dang, du_lieu, anh.content_type)

    if not MO_PHONG:
        if "kich_ban" in yeu_cau.query_params:
            raise loi_http(422, "KICH_BAN_KHONG_HOP_LE", "Chế độ nhận diện thật không nhận kịch bản mô phỏng")
        mo_hinh = getattr(yeu_cau.app.state, "mo_hinh", None)
        if mo_hinh is None:
            raise loi_http(503, "DICH_VU_CHUA_SAN_SANG", "Mô hình OCR container chưa sẵn sàng")
        gioi_han_ms = NGAN_SACH_SUY_LUAN_GIAY * 1000
        header = yeu_cau.headers.get(HEADER_NGAN_SACH)
        if header is not None:
            if len(header) > 9 or not header.isascii() or not header.isdecimal() or int(header) <= 0:
                raise loi_http(400, "NGAN_SACH_KHONG_HOP_LE", "Ngân sách OCR phải là số mili giây dương")
            gioi_han_ms = min(gioi_han_ms, int(header))

        ngan_sach = NganSachSuyLuan(bat_dau + gioi_han_ms / 1000)
        trang_thai_dich_vu = yeu_cau.app.state
        luot_cu = getattr(trang_thai_dich_vu, "luot_container", None)
        if luot_cu is not None and not luot_cu.done():
            raise loi_http(503, "DICH_VU_DANG_BAN", "Dịch vụ đang xử lý ảnh khác")
        con_lai = ngan_sach.han_gio - perf_counter()
        if con_lai <= 0:
            raise loi_http(503, "HET_NGAN_SACH", "Đã hết thời gian đọc ảnh")
        luot = asyncio.get_running_loop().run_in_executor(
            None, nhan_dien_bon_goc, du_lieu, mo_hinh, bat_dau, ngan_sach
        )
        trang_thai_dich_vu.luot_container = luot

        def ket_thuc(tac_vu):
            if trang_thai_dich_vu.luot_container is tac_vu:
                trang_thai_dich_vu.luot_container = None
            if not tac_vu.cancelled():
                tac_vu.exception()

        luot.add_done_callback(ket_thuc)
        theo_doi = asyncio.create_task(doi_ngat_ket_noi(yeu_cau, ngan_sach.ngat_ket_noi))
        try:
            xong, _ = await asyncio.wait({luot}, timeout=con_lai)
            if not xong:
                ngan_sach.ngat_ket_noi.set()
                LOGGER.warning("OCR Container quá hạn, chờ lượt cũ kết thúc: ngan_sach_ms=%s", gioi_han_ms)
                raise loi_http(503, "HET_NGAN_SACH", "Đã hết thời gian đọc ảnh")
            cac_ma = luot.result()
        except asyncio.CancelledError:
            ngan_sach.ngat_ket_noi.set()
            raise
        finally:
            theo_doi.cancel()
            with suppress(asyncio.CancelledError):
                await theo_doi
        ket_qua = tao_ket_qua_that(cac_ma, bat_dau, ngan_sach.da_cat_bot)
        if ngan_sach.da_cat_bot:
            LOGGER.info(
                "OCR Container dừng theo ngân sách hoặc kết nối: ngan_sach_ms=%s xu_ly_ms=%s so_luot=%s mat_ket_noi=%s co_ung_vien=%s",
                gioi_han_ms, ket_qua.thoi_gian_ms, ngan_sach.so_luot,
                ngan_sach.ngat_ket_noi.is_set(), bool(cac_ma),
            )
        return ket_qua

    if kich_ban == KichBan.DICH_VU_CHUA_SAN_SANG:
        raise loi_http(503, kich_ban.value, "Dịch vụ mô phỏng tạm thời chưa sẵn sàng")

    trang_thai = TrangThai(kich_ban.value)
    ma_ly_do, ma_container, checksum_hop_le, truong_nghi_ngo, ung_vien = KET_QUA_MO_PHONG[trang_thai]
    return KetQuaContainer(
        ma_truy_vet=uuid4(),
        trang_thai=trang_thai,
        ma_ly_do=ma_ly_do,
        truong_nghi_ngo=truong_nghi_ngo,
        thoi_gian_ms=int((perf_counter() - bat_dau) * 1000),
        du_lieu=DuLieuContainer(ma_container=ma_container, checksum_hop_le=checksum_hop_le, ung_vien=ung_vien),
    )
