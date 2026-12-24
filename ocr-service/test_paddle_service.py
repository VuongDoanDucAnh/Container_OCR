from decimal import Decimal
from io import BytesIO
import unittest
from unittest.mock import patch

import numpy as np
from fastapi.testclient import TestClient
from PIL import Image

from doc_odo import cat_dai_odo, chuan_bi_vung_odo
from doc_xang import UngVienSo, tong_hop_xang
from paddle_service import app


def tao_anh_png():
    with BytesIO() as luong, Image.new("RGB", (640, 480), "black") as anh:
        anh.save(luong, format="PNG")
        return luong.getvalue()


def hop_chu(text, x, y, w=80, h=18):
    return {"text": text, "confidence": 0.95, "box": [[x, y], [x + w, y], [x + w, y + h], [x, y + h]]}


def so_man_hinh(chuoi, y, x=0.5):
    return UngVienSo(chuoi, chuoi.replace(".", "").replace(",", ""), x, y, 0.04, 0.95)


class KiemThuHauXuLyXang(unittest.TestCase):
    def test_ket_hop_ba_dong_tu_cac_luot(self):
        luot_ocr = [[so_man_hinh("25000", .36)], [so_man_hinh("12.500", .48)], [so_man_hinh("20.000", .60)]]
        ket_qua = tong_hop_xang(luot_ocr)
        so = ket_qua["du_lieu"]
        self.assertEqual(ket_qua["trang_thai"], "CAN_XAC_NHAN")
        self.assertEqual(so["loai_anh"], "MAN_LED")
        self.assertTrue(so["can_xac_nhan"])
        self.assertTrue(so["khop_so_lieu"])
        self.assertEqual((so["so_lit"], so["don_gia"], so["thanh_tien_doc"]), (Decimal("12.500"), 20000, 250000))
        self.assertEqual(so["chuoi_thanh_tien"], "25000")
        self.assertEqual(so["he_so_gia_dinh"], 10)

    def test_so_hoc_lech_van_can_xac_nhan(self):
        ket_qua = tong_hop_xang([[so_man_hinh("100001", .36), so_man_hinh("12.500", .48), so_man_hinh("20.000", .60)]])
        self.assertEqual(ket_qua["ma_ly_do"], "SO_LIEU_KHONG_KHOP")
        self.assertFalse(ket_qua["du_lieu"]["khop_so_lieu"])
        self.assertTrue(ket_qua["du_lieu"]["can_xac_nhan"])

    def test_hai_bo_dien_tu_khop_so_hoc_van_co_the_mau_thuan(self):
        luot_1 = [so_man_hinh("25000", .36), so_man_hinh("12.500", .48), so_man_hinh("20.000", .60)]
        luot_2 = [so_man_hinh("30000", .36), so_man_hinh("15.000", .48), so_man_hinh("20.000", .60)]
        ket_qua = tong_hop_xang([luot_1, luot_2])
        self.assertEqual(ket_qua["trang_thai"], "MAU_THUAN")
        self.assertEqual(len(ket_qua["du_lieu"]["ung_vien_dien_tu"]), 2)
        self.assertNotIn("so_lit", ket_qua["du_lieu"])

    def test_voting_dong_ho_co_giu_so_khong_dau(self):
        a = so_man_hinh("0123456", .52)
        b = so_man_hinh("0123458", .52)
        ket_qua = tong_hop_xang([[a], [a, a], [a, b], [b]])
        self.assertEqual(ket_qua["trang_thai"], "CAN_XAC_NHAN")
        self.assertEqual(ket_qua["du_lieu"]["chi_so_cong_don"], "0123456")
        self.assertEqual(ket_qua["du_lieu"]["so_phieu"], 2)
        self.assertEqual(ket_qua["du_lieu"]["dong_thuan_phan_tram"], 50.0)
        self.assertNotIn("so_lit", ket_qua["du_lieu"])

    def test_dong_ho_co_co_the_mat_so_dau(self):
        for so, khac in (("729816", "1729816"), ("0123456", "123456")):
            a, b = so_man_hinh(so, .52), so_man_hinh(khac, .52)
            kq = tong_hop_xang([[a], [a], [a], [b]])
            self.assertEqual(kq["trang_thai"], "MAU_THUAN")
            self.assertNotIn("chi_so_cong_don", kq["du_lieu"])
            self.assertNotIn("so_lit", kq["du_lieu"])

    def test_voting_hoa_khong_chon_chi_so(self):
        a = so_man_hinh("123456", .52)
        b = so_man_hinh("123458", .52)
        ket_qua = tong_hop_xang([[a], [b], [a], [b]])
        self.assertEqual(ket_qua["trang_thai"], "MAU_THUAN")
        self.assertNotIn("chi_so_cong_don", ket_qua["du_lieu"])
        self.assertEqual(len(ket_qua["du_lieu"]["ung_vien_chi_so"]), 2)

    def test_cac_so_o_nhieu_vung_khong_duoc_bo_phieu_cung_nhau(self):
        a = so_man_hinh("123456", .35)
        b = so_man_hinh("123456", .69)
        ket_qua = tong_hop_xang([[a], [b], [a], [b]])
        self.assertEqual(ket_qua["trang_thai"], "KHONG_DOC_DUOC")
        self.assertNotIn("chi_so_cong_don", ket_qua["du_lieu"])


class KiemThuHopDongPaddle(unittest.TestCase):
    def setUp(self):
        self.http = TestClient(app)
        self.addCleanup(self.http.close)
        self.files = {"anh": ("anh.png", tao_anh_png(), "image/png")}

    def test_model_nhien_lieu_loi_khong_doi_trang_thai_odo(self):
        with patch.object(app.state, "ocr_odo", object(), create=True), patch.object(
            app.state, "ocr_xang", None, create=True
        ):
            sk_odo = self.http.get("/trang-thai?loai=odo")
            sk_xang = self.http.get("/trang-thai?loai=xang")
            doc_xang = self.http.post("/doc-hoa-don", files=self.files)
        self.assertEqual(sk_odo.status_code, 200)
        self.assertEqual(set(sk_odo.json()), {"phien_ban", "ma_truy_vet", "mo_phong", "trang_thai", "san_sang_model"})
        self.assertTrue(sk_odo.json()["san_sang_model"])
        self.assertEqual(sk_xang.status_code, 503)
        self.assertEqual(doc_xang.status_code, 503)
        self.assertEqual(doc_xang.json()["ma_loi"], "DICH_VU_CHUA_SAN_SANG")

    def test_odo_giu_truong_cu_va_khong_dung_chi_so_trip(self):
        for text, gia_tri, trang_thai in (
            ("ODO 123456 KM", 123456, "CAN_XAC_NHAN"),
            ("TRIP 1234.5 KM", None, "KHONG_DOC_DUOC"),
        ):
            with self.subTest(text=text), patch.object(app.state, "ocr_odo", object(), create=True), patch(
                "paddle_service.doc_anh_ocr", return_value=[hop_chu(text, 50, 70)]
            ):
                phan_hoi = self.http.post("/doc-odo", files=self.files)
                self.assertEqual(phan_hoi.status_code, 200)
                self.assertEqual(set(phan_hoi.json()["du_lieu"]), {
                    "loai_chi_so", "odo_tong", "quang_duong_chuyen", "don_vi", "ung_vien",
                })
                self.assertEqual(phan_hoi.json()["du_lieu"]["odo_tong"], gia_tri)
                self.assertEqual(phan_hoi.json()["trang_thai"], trang_thai)

    def test_vung_odo_chua_nhan_va_don_vi_hai_ben_chi_so(self):
        anh = np.full((600, 1000, 3), 24, dtype=np.uint8)
        anh[381:399, 104:146] = 92
        anh[372:408, 190:410] = 218
        anh[386:402, 417:444] = 150
        vung = chuan_bi_vung_odo(anh, 768)
        self.assertLess(vung.shape[0], cat_dai_odo(anh).shape[0])
        self.assertGreaterEqual(vung.shape[1], 340)
        self.assertGreater(np.count_nonzero((vung[:, :, 0] > 70) & (vung[:, :, 0] < 130)), 0)
        self.assertGreater(np.count_nonzero((vung[:, :, 0] > 135) & (vung[:, :, 0] < 185)), 0)
        self.assertGreaterEqual(np.count_nonzero(vung[:, :, 0] >= 210), 36 * 220)

    def test_vung_sang_rong_khong_lam_cat_khung_odo(self):
        anh = np.full((600, 1000, 3), 24, dtype=np.uint8)
        anh[335:438, 25:638] = 230
        self.assertEqual(chuan_bi_vung_odo(anh, 768).shape, cat_dai_odo(anh).shape)

    def test_odo_co_nhan_nhung_khong_ro_so_can_nhap_tay(self):
        for nhan, trang_thai, ma_ly_do in (
            ("ODO", "CAN_XAC_NHAN", "CHUA_DOC_RO_ODO_TONG"),
            ("TRIP", "KHONG_DOC_DUOC", "CHI_CO_TRIP"),
            ("000", "KHONG_DOC_DUOC", "KHONG_TIM_THAY_CHI_SO"),
        ):
            with self.subTest(nhan=nhan), patch.object(app.state, "ocr_odo", object(), create=True), patch(
                "paddle_service.doc_anh_ocr", return_value=[hop_chu(nhan, 50, 70)]
            ):
                phan_hoi = self.http.post("/doc-odo", files=self.files)

            self.assertEqual(phan_hoi.status_code, 200)
            self.assertEqual(phan_hoi.json()["trang_thai"], trang_thai)
            self.assertEqual(phan_hoi.json()["ma_ly_do"], ma_ly_do)
            self.assertIsNone(phan_hoi.json()["du_lieu"]["odo_tong"])
            self.assertIsNone(phan_hoi.json()["du_lieu"]["don_vi"])

    def test_odo_loa_che_so_khong_dien_san(self):
        for loa in (True, False):
            vung = np.zeros((100, 220, 3), dtype=np.uint8)
            if loa:
                vung[:, 100:106] = 240
            with self.subTest(loa=loa), patch.object(app.state, "ocr_odo", object(), create=True), patch(
                "paddle_service.chuan_bi_vung_odo", return_value=vung
            ), patch("paddle_service.doc_anh_ocr", return_value=[
                hop_chu("ODO", 30, 40, w=26), hop_chu("35165 KM", 64, 40, w=110)
            ]):
                kq = self.http.post("/doc-odo", files=self.files, headers={"X-AoDA-Ocr-Budget-Ms": "29000"}).json()
                self.assertEqual(kq["trang_thai"], "CAN_XAC_NHAN")
                self.assertEqual(kq["du_lieu"]["odo_tong"], None if loa else 35165)

    def test_odo_chi_ghep_don_vi_km_doc_duoc_cung_dong(self):
        for chu, y, don_vi in (("km", 40, "km"), ("km/h", 40, None), ("km", 105, None)):
            with self.subTest(chu=chu, y=y), patch.object(app.state, "ocr_odo", object(), create=True), patch(
                "paddle_service.doc_anh_ocr", return_value=[
                    hop_chu("ODO", 30, 40, w=26),
                    hop_chu("123456", 64, 40, w=90),
                    hop_chu(chu, 158, y, w=22),
                ]
            ):
                phan_hoi = self.http.post("/doc-odo", files=self.files, headers={"X-AoDA-Ocr-Budget-Ms": "29000"})
                self.assertEqual(phan_hoi.status_code, 200)
                self.assertEqual(phan_hoi.json()["du_lieu"]["odo_tong"], 123456)
                self.assertEqual(phan_hoi.json()["du_lieu"]["don_vi"], don_vi)

    def test_odo_bo_luot_bo_sung_khi_thieu_ngan_sach(self):
        thoi_gian = [100.0]

        def doc_mot_luot(*_):
            thoi_gian[0] += 23
            return [hop_chu("ODO 123456", 35, 45, w=120)]

        with patch.object(app.state, "ocr_odo", object(), create=True), patch(
            "paddle_service.perf_counter", side_effect=lambda: thoi_gian[0]
        ), patch("paddle_service.doc_anh_ocr", side_effect=doc_mot_luot) as doc:
            phan_hoi = self.http.post("/doc-odo", files=self.files, headers={"X-AoDA-Ocr-Budget-Ms": "29000"})

        self.assertEqual(phan_hoi.status_code, 200)
        self.assertEqual(phan_hoi.headers["X-AoDA-Ocr-Passes"], "1")
        self.assertEqual(phan_hoi.json()["ma_ly_do"], "HET_NGAN_SACH")
        self.assertEqual(phan_hoi.json()["du_lieu"]["odo_tong"], 123456)
        self.assertIsNone(phan_hoi.json()["du_lieu"]["don_vi"])
        self.assertEqual(doc.call_count, 1)

    def test_doc_hoa_don_tra_hop_dong_can_xac_nhan(self):
        cac_hop = [
            hop_chu("25000", 260, 170), hop_chu("12.500", 260, 230), hop_chu("20.000", 260, 290),
        ]
        with patch.object(app.state, "ocr_xang", object(), create=True), patch(
            "paddle_service.doc_anh_ocr", return_value=cac_hop
        ) as ocr:
            phan_hoi = self.http.post("/doc-hoa-don", files=self.files)
        self.assertEqual(phan_hoi.status_code, 200)
        self.assertEqual(ocr.call_count, 4)
        self.assertEqual(phan_hoi.json()["trang_thai"], "CAN_XAC_NHAN")
        self.assertTrue(phan_hoi.json()["du_lieu"]["can_xac_nhan"])
        self.assertEqual(phan_hoi.json()["du_lieu"]["thanh_tien_doc"], 250000)
        self.assertEqual(phan_hoi.json()["du_lieu"]["chi_so_cong_don"], None)

    def test_doc_hoa_don_tu_choi_anh_khong_hop_le(self):
        thieu_anh = self.http.post("/doc-hoa-don")
        anh_hong = self.http.post("/doc-hoa-don", files={"anh": ("anh.png", b"hong", "image/png")})
        self.assertEqual((thieu_anh.status_code, anh_hong.status_code), (400, 400))
        self.assertEqual(thieu_anh.json()["ma_loi"], "CHUA_CO_ANH")
        self.assertEqual(anh_hong.json()["ma_loi"], "ANH_KHONG_HOP_LE")


if __name__ == "__main__":
    unittest.main()
