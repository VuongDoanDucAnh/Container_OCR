import unittest
from io import BytesIO
from threading import Event
from time import perf_counter
from unittest.mock import patch
from uuid import UUID

from fastapi.testclient import TestClient
from PIL import Image
from PIL.PngImagePlugin import PngInfo

from container_service import (
    GIOI_HAN_ANH_BYTE,
    NGAN_SACH_SUY_LUAN_GIAY,
    NganSachSuyLuan,
    TrangThai,
    app,
    gom_ung_vien,
    nhan_dien_bon_goc,
    tao_ket_qua_that,
)
from doc_ma_container import doc_cac_ma


def tao_anh(dinh_dang="PNG", kich_thuoc=(16, 16), thong_tin_png=None):
    with Image.new("RGB", kich_thuoc, "white") as anh, BytesIO() as luong:
        anh.save(luong, format=dinh_dang, pnginfo=thong_tin_png)
        return luong.getvalue()


class KiemThuContainer(unittest.TestCase):
    def setUp(self):
        self.http = TestClient(app)
        self.addCleanup(self.http.close)
        self.anh_png = tao_anh()

    def gui_anh(self, anh=None, kieu="image/png", kich_ban=None):
        tham_so = {"kich_ban": kich_ban} if kich_ban is not None else None
        return self.http.post(
            "/doc-container",
            files={"anh": ("anh-thu", self.anh_png if anh is None else anh, kieu)},
            params=tham_so,
        )

    def kiem_tra_khung(self, phan_hoi, status_code):
        self.assertEqual(phan_hoi.status_code, status_code, phan_hoi.text)
        self.assertEqual(phan_hoi.headers["content-type"], "application/json")
        noi_dung = phan_hoi.json()
        self.assertEqual(noi_dung["phien_ban"], "1")
        self.assertIs(noi_dung["mo_phong"], True)
        self.assertEqual(UUID(noi_dung["ma_truy_vet"]).version, 4)
        return noi_dung

    def kiem_tra_loi(self, phan_hoi, status_code, ma_loi):
        noi_dung = self.kiem_tra_khung(phan_hoi, status_code)
        self.assertEqual(
            set(noi_dung), {"phien_ban", "mo_phong", "ma_truy_vet", "ma_loi", "loi"}
        )
        self.assertEqual(noi_dung["ma_loi"], ma_loi)
        self.assertTrue(noi_dung["loi"])

    def test_trang_thai(self):
        noi_dung = self.kiem_tra_khung(self.http.get("/trang-thai"), 200)
        self.assertEqual(noi_dung["trang_thai"], "OK")
        self.assertIs(noi_dung["san_sang_mo_phong"], True)
        self.assertIs(noi_dung["san_sang_model"], False)

    def test_mac_dinh_nhan_jpeg_va_png(self):
        for dinh_dang, kieu in [("JPEG", "image/jpeg"), ("PNG", "image/png")]:
            with self.subTest(dinh_dang=dinh_dang):
                noi_dung = self.kiem_tra_khung(self.gui_anh(tao_anh(dinh_dang), kieu), 200)
                self.assertEqual(noi_dung["trang_thai"], "DOC_DUOC")

    def test_bon_trang_thai(self):
        cac_truong_hop = [
            ("DOC_DUOC", None, "ZZZU1234564", True, [], []),
            ("CAN_XAC_NHAN", "KY_TU_KHONG_RO", "ZZZU1234564", True, ["ma_container"], ["ZZZU1234564"]),
            ("MAU_THUAN", "NHIEU_UNG_VIEN", None, None, ["ma_container"], ["ZMMU1234568", "ZMWU1234568"]),
            ("KHONG_DOC_DUOC", "KHONG_TIM_THAY_MA", None, None, [], []),
        ]
        for trang_thai, ma_ly_do, ma_container, checksum, truong_nghi_ngo, ung_vien in cac_truong_hop:
            with self.subTest(trang_thai=trang_thai):
                noi_dung = self.kiem_tra_khung(self.gui_anh(kich_ban=trang_thai), 200)
                self.assertEqual(set(noi_dung), {
                    "phien_ban", "mo_phong", "ma_truy_vet", "trang_thai",
                    "ma_ly_do", "truong_nghi_ngo", "thoi_gian_ms", "du_lieu",
                })
                self.assertEqual(noi_dung["trang_thai"], trang_thai)
                self.assertEqual(noi_dung["ma_ly_do"], ma_ly_do)
                self.assertEqual(noi_dung["truong_nghi_ngo"], truong_nghi_ngo)
                self.assertIs(type(noi_dung["thoi_gian_ms"]), int)
                self.assertGreaterEqual(noi_dung["thoi_gian_ms"], 0)
                self.assertEqual(noi_dung["du_lieu"], {
                    "ma_container": ma_container,
                    "checksum_hop_le": checksum,
                    "cach_doc": "DU_LIEU_MO_PHONG",
                    "ung_vien": ung_vien,
                })

    def test_thieu_anh_hoac_sai_ten_truong(self):
        self.kiem_tra_loi(self.http.post("/doc-container"), 400, "CHUA_CO_ANH")
        phan_hoi = self.http.post(
            "/doc-container", files={"tep": ("anh.png", self.anh_png, "image/png")}
        )
        self.kiem_tra_loi(phan_hoi, 400, "CHUA_CO_ANH")

    def test_anh_rong(self):
        self.kiem_tra_loi(self.gui_anh(b""), 400, "CHUA_CO_ANH")

    def test_multipart_khong_hop_le(self):
        phan_hoi = self.http.post(
            "/doc-container", headers={"Content-Type": "multipart/form-data"}, content=b"anh"
        )
        self.kiem_tra_loi(phan_hoi, 400, "MULTIPART_KHONG_HOP_LE")

    def test_anh_hong_hoac_bi_cat(self):
        for anh in [b"khong phai anh", self.anh_png[:40]]:
            with self.subTest(anh=anh):
                self.kiem_tra_loi(self.gui_anh(anh), 400, "ANH_KHONG_HOP_LE")

    def test_tu_choi_gif_va_kieu_noi_dung_khong_khop(self):
        for anh, kieu in [
            (tao_anh("GIF"), "image/gif"),
            (tao_anh("GIF"), "image/png"),
            (self.anh_png, "image/jpeg"),
        ]:
            with self.subTest(kieu=kieu):
                self.kiem_tra_loi(self.gui_anh(anh, kieu), 415, "DINH_DANG_KHONG_HO_TRO")

    def test_gioi_han_dung_10_mib(self):
        thong_tin = PngInfo()
        thong_tin.add_text("a", "")
        phan_chen = GIOI_HAN_ANH_BYTE - len(tao_anh(thong_tin_png=thong_tin))
        for so_byte_them in (0, 1):
            with self.subTest(so_byte_them=so_byte_them):
                thong_tin = PngInfo()
                thong_tin.add_text("a", "x" * (phan_chen + so_byte_them))
                anh = tao_anh(thong_tin_png=thong_tin)
                self.assertEqual(len(anh), GIOI_HAN_ANH_BYTE + so_byte_them)
                phan_hoi = self.gui_anh(anh)
                if so_byte_them == 0:
                    self.kiem_tra_khung(phan_hoi, 200)
                else:
                    self.kiem_tra_loi(phan_hoi, 413, "ANH_QUA_LON")

    def test_qua_so_diem_anh(self):
        anh = tao_anh(kich_thuoc=(5001, 5000))
        self.kiem_tra_loi(self.gui_anh(anh), 413, "ANH_QUA_NHIEU_DIEM_ANH")

    def test_kich_ban_khong_hop_le(self):
        self.kiem_tra_loi(self.gui_anh(kich_ban="SAI"), 422, "KICH_BAN_KHONG_HOP_LE")

    def test_qua_han_khong_chay_chong_va_tu_phuc_hoi(self):
        tha = Event()
        xong = Event()

        def cham(*args):
            tha.wait(6)
            xong.set()
            return []

        import cv2
        with TestClient(app) as http, patch("container_service.MO_PHONG", False), patch.object(
            app.state, "mo_hinh", object(), create=True
        ), patch("container_service.suy_luan", side_effect=cham) as doc, patch(
            "container_service.lay_khung_ky_tu", return_value=[]
        ):
            def gui(ms):
                return http.post("/doc-container", files={"anh": ("a.png", self.anh_png, "image/png")},
                                 headers={"X-AoDA-Ocr-Budget-Ms": str(ms)})

            try:
                phan_hoi = gui(1500)
                self.kiem_tra_loi(phan_hoi, 503, "HET_NGAN_SACH")
                self.assertFalse(xong.is_set())
                self.kiem_tra_loi(gui(3000), 503, "DICH_VU_DANG_BAN")
                self.assertEqual(doc.call_count, 1)
            finally:
                tha.set()
            self.assertTrue(xong.wait(3))
            for _ in range(50):
                if getattr(app.state, "luot_container", None) is None:
                    break
                Event().wait(0.02)
            self.assertEqual(doc.call_count, 1)
            self.assertEqual(gui(4000).status_code, 200)

    def test_dich_vu_chua_san_sang(self):
        phan_hoi = self.gui_anh(kich_ban="DICH_VU_CHUA_SAN_SANG")
        self.kiem_tra_loi(phan_hoi, 503, "DICH_VU_CHUA_SAN_SANG")


class KiemThuSuyLuanThichUng(unittest.TestCase):
    MA_MAU = "ZMMU1234568"
    MA_KHAC = "ZMWU1234568"

    def tao_khung(self, ma, *, diem=0.95, cao=14, thieu_vi_tri=None):
        return [
            {"c": c, "x": 100 + i * 18, "y": 80, "w": 11, "h": cao, "s": diem}
            for i, c in enumerate(ma) if i != thieu_vi_tri
        ]

    def chay_pipeline(self, cac_khung, *, so_giay=NGAN_SACH_SUY_LUAN_GIAY, thoi_gian_moi_luot=0):
        bat_dau = hien_tai = 100.0
        ngan_sach = NganSachSuyLuan(bat_dau + so_giay)
        anh = tao_anh(kich_thuoc=(640, 360))

        def tinh_thoi_gian_luot(*_):
            nonlocal hien_tai
            hien_tai += thoi_gian_moi_luot

        with patch("container_service.perf_counter", side_effect=lambda: hien_tai), patch(
            "container_service.suy_luan", side_effect=tinh_thoi_gian_luot
        ) as suy_luan, patch(
            "container_service.lay_khung_ky_tu", side_effect=cac_khung
        ):
            ung_vien = nhan_dien_bon_goc(anh, object(), bat_dau, ngan_sach)
            ket_qua = tao_ket_qua_that(ung_vien, bat_dau, ngan_sach.da_cat_bot)
        return ket_qua, suy_luan.call_args_list

    def test_khung_goc_va_vung_cat_dong_thuan(self):
        khung = self.tao_khung(self.MA_MAU)
        ket_qua, cac_luot = self.chay_pipeline([khung, [], [], [], khung])
        self.assertEqual(ket_qua.trang_thai, TrangThai.DOC_DUOC)
        self.assertEqual(ket_qua.du_lieu.ma_container, self.MA_MAU)
        self.assertEqual(len(cac_luot), 5)

    def test_mot_ma_hop_le_tu_cung_khung_goc_can_xac_nhan(self):
        khung = self.tao_khung(self.MA_MAU)
        ket_qua, cac_luot = self.chay_pipeline([khung] * 4, so_giay=2.75, thoi_gian_moi_luot=0.5)
        self.assertEqual(len(cac_luot), 4)
        self.assertEqual(ket_qua.trang_thai, TrangThai.CAN_XAC_NHAN)
        self.assertTrue(ket_qua.du_lieu.checksum_hop_le)
        self.assertEqual(ket_qua.ma_ly_do, "HET_NGAN_SACH")
        self.assertEqual(ket_qua.du_lieu.ung_vien, [self.MA_MAU])

    def test_ngan_sach_da_het_khong_khoi_dong_yolo(self):
        ket_qua, cac_luot = self.chay_pipeline([], so_giay=0)
        self.assertEqual(len(cac_luot), 0)
        self.assertEqual(ket_qua.trang_thai, TrangThai.KHONG_DOC_DUOC)
        self.assertEqual(ket_qua.ma_ly_do, "HET_NGAN_SACH")
        self.assertEqual(ket_qua.du_lieu.ung_vien, [])

    def test_luot_dang_chay_vuot_han_van_giu_ung_vien(self):
        khung = self.tao_khung(self.MA_MAU)
        ket_qua, cac_luot = self.chay_pipeline([khung], so_giay=1.25, thoi_gian_moi_luot=1.5)
        self.assertEqual(len(cac_luot), 1)
        self.assertEqual(ket_qua.trang_thai, TrangThai.CAN_XAC_NHAN)
        self.assertEqual(ket_qua.ma_ly_do, "HET_NGAN_SACH")
        self.assertEqual(ket_qua.du_lieu.ung_vien, [self.MA_MAU])

    def test_thu_hai_luot_bo_sung_khi_con_tin_hieu_chu_nho(self):
        thieu = self.tao_khung(self.MA_MAU, cao=8, thieu_vi_tri=7)
        ket_qua, cac_luot = self.chay_pipeline([[], [], [], [], thieu, thieu])
        self.assertEqual(len(cac_luot), 6)
        self.assertEqual(cac_luot[-1].args[2], 1920)
        self.assertEqual(ket_qua.trang_thai, TrangThai.CAN_XAC_NHAN)

    def test_khong_doc_lai_lan_hai_khi_vung_cat_khong_co_ky_tu(self):
        ket_qua, cac_luot = self.chay_pipeline([[], [], [], [], []])
        self.assertEqual(len(cac_luot), 5)
        self.assertEqual(ket_qua.trang_thai, TrangThai.KHONG_DOC_DUOC)

    def test_hai_ma_cung_hop_checksum_duoc_giu_nguyen(self):
        khung = self.tao_khung(self.MA_MAU)
        khung_khac = self.tao_khung(self.MA_KHAC)
        ket_qua, cac_luot = self.chay_pipeline([khung, [], [], [], khung_khac])
        self.assertEqual(len(cac_luot), 5)
        self.assertEqual(ket_qua.trang_thai, TrangThai.MAU_THUAN)
        self.assertIsNone(ket_qua.du_lieu.ma_container)
        self.assertCountEqual(ket_qua.du_lieu.ung_vien, [self.MA_MAU, self.MA_KHAC])

    def test_hai_luot_diem_thap_hoac_cung_vung_khong_du_bang_chung(self):
        vung = (0, 0, 350, 140)
        for tinh_huong, nguon, diem in [("cung_vung", vung, 0.95), ("diem_thap", None, 0.70)]:
            with self.subTest(tinh_huong=tinh_huong):
                ket_qua = {}
                gom_ung_vien(ket_qua, doc_cac_ma(self.tao_khung(self.MA_MAU, diem=diem)), nguon)
                gom_ung_vien(ket_qua, doc_cac_ma(self.tao_khung(self.MA_MAU)), vung)
                phan_hoi = tao_ket_qua_that(ket_qua, perf_counter())
                self.assertEqual(phan_hoi.trang_thai, TrangThai.CAN_XAC_NHAN)


if __name__ == "__main__":
    unittest.main()
