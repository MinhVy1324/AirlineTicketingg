using AirlineTicketing.BUS;
using AirlineTicketing.DAL;
using AirlineTicketing.Domain;
using Microsoft.EntityFrameworkCore;

namespace AirlineTicketing.Web.Infrastructure;

public static class DbSeeder
{
    private static readonly TimeSpan Vn = TimeSpan.FromHours(7);

    public static async Task SeedAsync(AppDbContext db, DateTimeOffset now, CancellationToken ct = default)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await BookingCheckoutService.LockAsync(db, ct);
        if (!await db.TaiKhoans.AnyAsync(ct))
            await SeedDemoDataAsync(db, ct);
<<<<<<< Updated upstream
=======
        await AddDemoStaffAsync(db, now, ct);
        await EnsureExpandedFleetAndCatalogAsync(db, now, ct);
>>>>>>> Stashed changes
        await AddMissingFlightsAsync(db, now, ct);
        await EnsureObjectiveRevenueDatasetAsync(db, now, ct);
        await transaction.CommitAsync(ct);
    }

    public static async Task<int> RefreshFlightScheduleAsync(AppDbContext db, DateTimeOffset now, CancellationToken ct = default)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await BookingCheckoutService.LockAsync(db, ct);
        var added = await AddMissingFlightsAsync(db, now, ct);
        await transaction.CommitAsync(ct);
        return added;
    }

    private static async Task SeedDemoDataAsync(AppDbContext db, CancellationToken ct)
    {
        var nowVn = new DateTimeOffset(2026, 11, 1, 10, 0, 0, Vn);
        var now = nowVn.ToUniversalTime();
        var rng = new Random(20261108);

        // --- Airports ---
        var airports = new[]
        {
            A("SGN", "Tân Sơn Nhất", "TP. Hồ Chí Minh", "Việt Nam"),
            A("HAN", "Nội Bài", "Hà Nội", "Việt Nam"),
            A("DAD", "Đà Nẵng", "Đà Nẵng", "Việt Nam"),
            A("PQC", "Phú Quốc", "Phú Quốc", "Việt Nam"),
            A("CXR", "Cam Ranh", "Khánh Hòa", "Việt Nam"),
            A("HUI", "Phú Bài", "Huế", "Việt Nam"),
            A("VCA", "Cần Thơ", "Cần Thơ", "Việt Nam"),
            A("HPH", "Cát Bi", "Hải Phòng", "Việt Nam"),
            A("DLI", "Liên Khương", "Đà Lạt", "Việt Nam"),
            A("VII", "Vinh", "Nghệ An", "Việt Nam"),
            A("BMT", "Buôn Ma Thuột", "Đắk Lắk", "Việt Nam"),
            A("UIH", "Phù Cát", "Bình Định", "Việt Nam"),
        };
        db.SanBays.AddRange(airports);
        await db.SaveChangesAsync(ct);
        var ap = airports.ToDictionary(x => x.MaSanBay, x => x);

        // --- Airlines ---
        var airlines = new[]
        {
            H("VN", "Vietnam Airlines", "HVN"),
            H("VJ", "Vietjet Air", "VJC"),
            H("QH", "Bamboo Airways", "BAV"),
            H("BL", "Pacific Airlines", "PIC"),
            H("VU", "Vietravel Airlines", "VAG"),
        };
        db.HangHangKhongS.AddRange(airlines);
        await db.SaveChangesAsync(ct);
        var al = airlines.ToDictionary(x => x.MaHang, x => x);

        // --- Aircraft ---
        var aircraft = new[]
        {
            M("VN-A321", "Airbus A321", 184),
            M("VN-A350", "Airbus A350", 305),
            M("VJ-A320", "Airbus A320", 180),
            M("VJ-A321N", "Airbus A321neo", 230),
            M("QH-B789", "Boeing 787-9", 294),
            M("BL-A320", "Airbus A320", 180),
            M("VU-A321", "Airbus A321", 220),
            M("VN-ATR72", "ATR 72-500", 68),
        };
        db.MayBays.AddRange(aircraft);
        await db.SaveChangesAsync(ct);
        var ac = aircraft.ToDictionary(x => x.MaMayBay, x => x);

        // --- Routes (both directions for key pairs) ---
        var routeDefs = new (string di, string den, int km)[]
        {
            ("SGN","HAN",1160), ("HAN","SGN",1160),
            ("SGN","DAD",610), ("DAD","SGN",610),
            ("HAN","DAD",630), ("DAD","HAN",630),
            ("SGN","PQC",300), ("PQC","SGN",300),
            ("SGN","CXR",310), ("CXR","SGN",310),
            ("HAN","PQC",1220), ("PQC","HAN",1220),
            ("SGN","DLI",230), ("DLI","SGN",230),
            ("SGN","HUI",670), ("HUI","SGN",670),
            ("HAN","HUI",540), ("HUI","HAN",540),
            ("SGN","VCA",170), ("VCA","SGN",170),
            ("HAN","VII",290), ("VII","HAN",290),
            ("SGN","BMT",350), ("BMT","SGN",350),
            ("SGN","UIH",430), ("UIH","SGN",430),
            ("HAN","HPH",100), ("HPH","HAN",100),
        };
        var routes = routeDefs.Select(r => new TuyenBay { SanBayDiId = ap[r.di].Id, SanBayDenId = ap[r.den].Id, ThoiLuongDuKienPhut = r.km <= 350 ? 75 : r.km <= 700 ? 95 : 130, DangKhaiThac = true }).ToList();
        db.TuyenBays.AddRange(routes);
        await db.SaveChangesAsync(ct);
        var rt = routeDefs.Zip(routes, (d, r) => (key: $"{d.di}-{d.den}", route: r)).ToDictionary(x => x.key, x => x.route);

        // --- Flights (many dates/routes/times) ---
        var flights = new List<ChuyenBay>();
        var baseDay = new DateTimeOffset(2026, 10, 25, 0, 0, 0, Vn); // include past+upcoming
        var airlineCycle = new[] { ("VN","VN-A321"), ("VJ","VJ-A320"), ("QH","QH-B789"), ("VN","VN-A350"), ("VJ","VJ-A321N"), ("BL","BL-A320"), ("VU","VU-A321") };
        var timeSlots = new[] { (h:6,m:0,dur:125), (h:8,m:30,dur:125), (h:11,m:0,dur:125), (h:14,m:15,dur:125), (h:17,m:40,dur:125), (h:20,m:10,dur:125) };
        int fIdx = 0;
        foreach (var (di, den, km) in routeDefs.Where(r => string.Compare(r.di, r.den, StringComparison.Ordinal) < 0)) // one direction seed, add both
        {
            foreach (var dir in new[] { (di, den), (den, di) })
            {
                var maTuyen = $"{dir.Item1}-{dir.Item2}";
                if (!rt.ContainsKey(maTuyen)) continue;
                var dur = km <= 350 ? 75 : km <= 700 ? 95 : 130;
                for (int day = 0; day < 21; day++) // 3 weeks of flights
                {
                    int slotsPerDay = (dir.Item1 is "SGN" or "HAN") && (dir.Item2 is "SGN" or "HAN" or "DAD") ? 4 : 2;
                    for (int s = 0; s < slotsPerDay; s++)
                    {
                        var slot = timeSlots[(fIdx + s) % timeSlots.Length];
                        var (alCode, acCode) = airlineCycle[(fIdx + day + s) % airlineCycle.Length];
                        var dep = baseDay.AddDays(day).AddHours(slot.h).AddMinutes(slot.m + (fIdx % 3) * 5);
                        var arr = dep.AddMinutes(dur + (s % 2 == 0 ? 0 : 10));
                        var basePrice = km <= 350 ? 950000m : km <= 700 ? 1350000m : 1650000m;
                        basePrice += (s % 3) * 150000m + (day % 5) * 50000m;
                        var depUtc = dep.ToUniversalTime();
                        var arrUtc = arr.ToUniversalTime();
                        var status = depUtc < now.AddHours(-3) ? TrangThaiChuyenBay.HoanTat
                            : depUtc < now ? TrangThaiChuyenBay.DangBay
                            : TrangThaiChuyenBay.DuKien;
                        var soHieu = $"{alCode}{1000 + fIdx}";
                        flights.Add(new ChuyenBay
                        {
                            SoHieu = soHieu,
                            TuyenBayId = rt[maTuyen].Id,
                            MayBayId = ac.ContainsKey(acCode) ? ac[acCode].Id : ac.Values.First().Id,
                            HangHangKhongId = al[alCode].Id,
                            GioKhoiHanh = depUtc,
                            GioHaCanh = arrUtc,
                            GiaCoBan = basePrice,
                            TrangThai = status
                        });
                        fIdx++;
                    }
                }
            }
        }
        db.ChuyenBays.AddRange(flights);
        await db.SaveChangesAsync(ct);

        // --- Fare classes for every flight (2 classes) ---
        var fareClasses = new List<HangVe>(flights.Count * 2);
        foreach (var f in flights)
        {
            var cap = ac.Values.FirstOrDefault(a => a.Id == f.MayBayId)?.SoGhe ?? 180;
            int eco = Math.Max(20, cap - 16);
            int biz = Math.Min(16, Math.Max(4, cap - eco));
            fareClasses.Add(new HangVe { ChuyenBayId = f.Id, MaHang = "ECO", TenHang = "Phổ thông Tiết kiệm", NhomHang = "Phổ thông", GiaCoBan = f.GiaCoBan, SoGhe = eco, SoGheDaBan = Math.Min(eco - 5, rng.Next(10, eco)), HanhLyXachTayKg = 7, HanhLyKyGuiKg = 0, PhiDoi = 360000m, PhiHoan = 500000m, DangMoBan = true });
            fareClasses.Add(new HangVe { ChuyenBayId = f.Id, MaHang = "STD", TenHang = "Phổ thông Tiêu chuẩn", NhomHang = "Phổ thông", GiaCoBan = f.GiaCoBan + 300000m, SoGhe = biz, SoGheDaBan = Math.Min(biz, rng.Next(0, biz + 1)), HanhLyXachTayKg = 10, HanhLyKyGuiKg = 23, PhiDoi = 200000m, PhiHoan = 350000m, DangMoBan = true });
        }
        db.HangVes.AddRange(fareClasses);
        await db.SaveChangesAsync(ct);

        // --- Settings ---
        db.CauHinhHeThongs.AddRange(
            C("booking.hold_minutes", "15", "Booking", "Thời gian giữ chỗ (phút)", now),
            C("booking.service_fee", "70000", "Booking", "Phí dịch vụ mặc định (VND)", now),
            C("booking.tax_default", "380000", "Booking", "Thuế/phí mặc định mỗi khách (VND)", now),
            C("policy.change_fee", "360000", "Policy", "Phí đổi vé mặc định (VND)", now),
            C("policy.refund_fee", "500000", "Policy", "Phí hoàn vé mặc định (VND)", now),
            C("contact.hotline", "1900 636 063", "Contact", "Hotline hỗ trợ", now),
            C("contact.email", "support@aeroviet.vn", "Contact", "Email hỗ trợ", now)
        );

        // --- Accounts ---
        var accounts = new[]
        {
            TK("admin", "admin@aeroviet.vn", "Trần Hoàng Tùng", VaiTro.Admin, "NV-001", TrangThaiTaiKhoan.HoatDong, now),
            TK("manager", "long.manager@example.com", "Lê Quốc Long", VaiTro.Manager, "NV-002", TrangThaiTaiKhoan.HoatDong, now),
            TK("manager.ha", "ha.manager@example.com", "Phạm Thanh Hà", VaiTro.Manager, "NV-003", TrangThaiTaiKhoan.HoatDong, now),
            TK("manager.minh", "minh.manager@example.com", "Nguyễn Văn Minh", VaiTro.Manager, "NV-004", TrangThaiTaiKhoan.HoatDong, now),
            TK("minhanh", "minhanh@example.com", "Nguyễn Minh Anh", VaiTro.KhachHang, null, TrangThaiTaiKhoan.HoatDong, now),
            TK("nam.user", "nam.user@example.com", "Đỗ Đức Nam", VaiTro.KhachHang, null, TrangThaiTaiKhoan.BiKhoa, now),
            TK("linh.tran", "linh.tran@example.com", "Trần Mai Linh", VaiTro.KhachHang, null, TrangThaiTaiKhoan.HoatDong, now),
            TK("bao.ngoc", "baongoc@example.com", "Trần Bảo Ngọc", VaiTro.KhachHang, null, TrangThaiTaiKhoan.HoatDong, now),
            TK("hai.dang", "haidang@example.com", "Phạm Hải Đăng", VaiTro.KhachHang, null, TrangThaiTaiKhoan.HoatDong, now),
            TK("thu.ha", "thuha@example.com", "Đặng Thu Hà", VaiTro.KhachHang, null, TrangThaiTaiKhoan.HoatDong, now),
            TK("tuan.kiet", "tuankiet@example.com", "Hoàng Tuấn Kiệt", VaiTro.KhachHang, null, TrangThaiTaiKhoan.HoatDong, now),
            TK("hoai.an", "hoaian@example.com", "Phạm Hoài An", VaiTro.KhachHang, null, TrangThaiTaiKhoan.HoatDong, now),
        };
        db.TaiKhoans.AddRange(accounts);
        await db.SaveChangesAsync(ct);

        // --- Customers ---
        var customers = new[]
        {
            K("Nguyễn Minh Anh", "minhanh@example.com", "0912345678", now),
            K("Trần Mai Linh", "linh.tran@example.com", "0987654321", now),
            K("Đỗ Đức Nam", "nam.user@example.com", "0900001122", now),
            K("Lê Quốc Bảo", "bao.le@example.com", "0911223344", now),
            K("Phạm Thu Hà", "ha.pham@example.com", "0933445566", now),
            K("Trần Bảo Ngọc", "baongoc@example.com", "0944556677", now),
            K("Phạm Hải Đăng", "haidang@example.com", "0955667788", now),
            K("Đặng Thu Hà", "thuha@example.com", "0966778899", now),
            K("Hoàng Tuấn Kiệt", "tuankiet@example.com", "0977889900", now),
            K("Phạm Hoài An", "hoaian@example.com", "0988990011", now),
            K("Vũ Thanh Tâm", "thanhtam@example.com", "0911002200", now),
            K("Ngô Gia Hân", "giahan@example.com", "0922003300", now),
        };
        db.KhachHangs.AddRange(customers);
        await db.SaveChangesAsync(ct);

        // --- Passengers ---
        var paxDefs = new (string name, string nat, string? pp, DateOnly? dob)[]
        {
            ("NGUYEN MINH ANH","Việt Nam","079098001234", new DateOnly(1998,8,15)),
            ("TRAN MAI LINH","Việt Nam","079099005678", new DateOnly(1995,3,22)),
            ("DO DUC NAM","Việt Nam","079097009999", new DateOnly(1992,12,1)),
            ("LE QUOC BAO","Việt Nam",null, new DateOnly(2000,5,10)),
            ("PHAM THU HA","Việt Nam","079096001111", new DateOnly(1997,7,7)),
            ("TRAN BAO NGOC","Việt Nam","079095002222", new DateOnly(1999,1,19)),
            ("PHAM HAI DANG","Việt Nam","079094003333", new DateOnly(1996,11,30)),
            ("DANG THU HA","Việt Nam","079093004444", new DateOnly(1994,4,25)),
            ("HOANG TUAN KIET","Việt Nam","079092005555", new DateOnly(1993,9,9)),
            ("PHAM HOAI AN","Việt Nam","079091006666", new DateOnly(2001,6,14)),
            ("VU THANH TAM","Việt Nam","079090007777", new DateOnly(1990,2,28)),
            ("NGO GIA HAN","Việt Nam","079089008888", new DateOnly(2002,10,5)),
        };
        var passengers = paxDefs.Select(p => new HanhKhach { HoTen = p.name, QuocTich = p.nat, SoHoChieu = p.pp, NgaySinh = p.dob }).ToList();
        db.HanhKhachs.AddRange(passengers);
        await db.SaveChangesAsync(ct);

        // pick upcoming & past flights for bookings
        var upcomingFlights = flights.Where(f => f.GioKhoiHanh > now.AddHours(6)).OrderBy(f => f.GioKhoiHanh).Take(80).ToList();
        var pastFlights = flights.Where(f => f.GioHaCanh < now).OrderByDescending(f => f.GioHaCanh).Take(40).ToList();
        var flightPool = upcomingFlights.Concat(pastFlights).ToList();
        if (flightPool.Count == 0) flightPool = flights.Take(20).ToList();

        // --- Bookings + tickets + payments ---
        var bookings = new List<DatVe>();
        var tickets = new List<Ve>();
        var payments = new List<ThanhToan>();
        var bookingStates = new[] { TrangThaiDatVe.DaXacNhan, TrangThaiDatVe.DaXacNhan, TrangThaiDatVe.ChoThanhToan, TrangThaiDatVe.DaHuy, TrangThaiDatVe.HetHan, TrangThaiDatVe.DaXacNhan };
        for (int i = 0; i < 36; i++)
        {
            var cust = customers[i % customers.Length];
            var pax = passengers[i % passengers.Count];
            var fl = flightPool[i % flightPool.Count];
            var state = bookingStates[i % bookingStates.Length];
            var maDatVe = $"AV{(100000 + i * 37):D6}".Substring(0, 8).Replace("AV10", "AV") + ((i % 26) + 'A');
            // ensure 6 chars-ish alnum PNR
            maDatVe = $"AV{(char)('A' + (i % 26))}{(i % 10)}{(char)('K' + (i % 10))}{(i % 9 + 1)}{(char)('M' - (i % 10))}";
            var total = fl.GiaCoBan + 380000m + 70000m + (i % 3 == 0 ? 250000m : 0m);
            var dv = new DatVe
            {
                MaDatVe = maDatVe,
                KhachHangId = cust.Id,
                NgayDat = now.AddDays(- (i % 14)).AddMinutes(-i * 7),
                TrangThai = state,
                TongTien = total,
                DonViTienTe = "VND",
                HetHanGiuCho = state == TrangThaiDatVe.ChoThanhToan ? now.AddMinutes(15) : now.AddDays(-1),
                NgayXacNhan = state == TrangThaiDatVe.DaXacNhan ? now.AddDays(-(i % 10)) : null,
                ThuePhi = 380000m,
                PhiDichVu = 70000m,
                PhiHanhLy = i % 3 == 0 ? 250000m : 0m,
                EmailLienHe = cust.Email,
                SoDienThoaiLienHe = cust.SoDienThoai,
                GhiChu = i % 5 == 0 ? "Yêu cầu ghế cạnh cửa sổ" : null
            };
            bookings.Add(dv);
        }
        db.DatVes.AddRange(bookings);
        await db.SaveChangesAsync(ct);

        for (int i = 0; i < bookings.Count; i++)
        {
            var dv = bookings[i];
            var fl = flightPool[i % flightPool.Count];
            var pax = passengers[i % passengers.Count];
            var veState = dv.TrangThai == TrangThaiDatVe.DaXacNhan ? TrangThaiVe.DaPhatHanh
                : dv.TrangThai == TrangThaiDatVe.DaHuy ? TrangThaiVe.DaHuy
                : dv.TrangThai == TrangThaiDatVe.HetHan ? TrangThaiVe.DaHuy
                : TrangThaiVe.TamGiu;
            // MaVe is unique (IX_Ves_MaVe). Use a placeholder for non-issued tickets.
            var maVe = veState == TrangThaiVe.DaPhatHanh ? $"738 24{(10000000 + i * 913):D8}" : $"TMP{i + 1:D10}";
            tickets.Add(new Ve
            {
                MaVe = maVe,
                ChuyenBayId = fl.Id,
                DatVeId = dv.Id,
                HanhKhachId = pax.Id,
                SoGhe = veState == TrangThaiVe.DaPhatHanh ? $"{12 + (i % 18)}{(char)('A' + (i % 6))}" : $"W{i:D4}",
                HangVe = i % 4 == 0 ? "Thương gia" : "Phổ thông",
                GiaVe = fl.GiaCoBan + (i % 4 == 0 ? 800000m : 300000m),
                TrangThai = veState,
                NgayPhatHanh = veState == TrangThaiVe.DaPhatHanh ? dv.NgayXacNhan : null,
                HanhLyXachTayKg = 10,
                HanhLyKyGuiKg = i % 4 == 0 ? 32 : 23,
                PhiDoi = 360000m,
                PhiHoan = 500000m
            });
        }
        db.Ves.AddRange(tickets);
        await db.SaveChangesAsync(ct);

        for (int i = 0; i < bookings.Count; i++)
        {
            var dv = bookings[i];
            if (dv.TrangThai == TrangThaiDatVe.DaXacNhan)
            {
                payments.Add(new ThanhToan { DatVeId = dv.Id, SoTien = dv.TongTien, DonViTienTe = "VND", PhuongThuc = (i % 2 == 0 ? PhuongThucThanhToan.TheNganHang : PhuongThucThanhToan.ViDienTu), NhaCungCap = "VNPAY", TrangThai = TrangThaiThanhToan.ThanhCong, MaGiaoDich = $"TX{2026110000 + i}", NgayTao = dv.NgayDat, NgayHoanTat = dv.NgayDat.AddMinutes(2) });
            }
            else if (dv.TrangThai == TrangThaiDatVe.ChoThanhToan)
            {
                payments.Add(new ThanhToan { DatVeId = dv.Id, SoTien = dv.TongTien, DonViTienTe = "VND", PhuongThuc = PhuongThucThanhToan.TheNganHang, NhaCungCap = "VNPAY", TrangThai = TrangThaiThanhToan.ChoXuLy, MaGiaoDich = $"TX{2026110000 + i}", NgayTao = dv.NgayDat });
            }
            else if (dv.TrangThai == TrangThaiDatVe.DaHuy && i % 2 == 0)
            {
                payments.Add(new ThanhToan { DatVeId = dv.Id, SoTien = dv.TongTien, DonViTienTe = "VND", PhuongThuc = PhuongThucThanhToan.TheNganHang, NhaCungCap = "VNPAY", TrangThai = TrangThaiThanhToan.ThanhCong, MaGiaoDich = $"TX{2026110000 + i}", NgayTao = dv.NgayDat, NgayHoanTat = dv.NgayDat.AddMinutes(2) });
            }
        }
        db.ThanhToans.AddRange(payments);

        // --- Change/refund requests ---
        var manager = accounts.FirstOrDefault(a => a.VaiTro == VaiTro.Manager);
        var reqs = new List<YeuCauDoiHoan>();
        var confirmedBookings = bookings.Where(b => b.TrangThai == TrangThaiDatVe.DaXacNhan).Take(10).ToList();
        for (int i = 0; i < Math.Min(8, confirmedBookings.Count); i++)
        {
            var dv = confirmedBookings[i];
            bool isRefund = i % 2 == 0;
            var status = i switch { 0 => TrangThaiYeuCau.ChoDuyet, 1 => TrangThaiYeuCau.DaDuyet, 2 => TrangThaiYeuCau.DaDuyet, 3 => TrangThaiYeuCau.HoanTat, 4 => TrangThaiYeuCau.TuChoi, _ => TrangThaiYeuCau.ChoDuyet };
            var soTienHoan = isRefund ? Math.Max(0, dv.TongTien - 500000m - 70000m - dv.PhiHanhLy) : 0m;
            reqs.Add(new YeuCauDoiHoan
            {
                MaYeuCau = isRefund ? $"RF-{1030 + i}" : $"CH-{1030 + i}",
                DatVeId = dv.Id,
                LoaiYeuCau = isRefund ? LoaiYeuCau.HoanVe : LoaiYeuCau.DoiVe,
                LyDo = isRefund ? "Thay đổi kế hoạch cá nhân" : "Muốn đổi sang chuyến khác",
                ThongTinBoSung = isRefund ? "Không còn nhu cầu thực hiện hành trình." : "Ưu tiên chuyến buổi chiều.",
                TrangThai = status,
                PhiDoi = isRefund ? 0m : 360000m,
                PhiHoan = isRefund ? 500000m : 0m,
                PhiDichVuKhongHoan = 70000m,
                PhiHanhLyKhongHoan = dv.PhiHanhLy,
                SoTienHoan = status is TrangThaiYeuCau.DaDuyet or TrangThaiYeuCau.DaDuyet or TrangThaiYeuCau.HoanTat ? soTienHoan : 0m,
                PhuongThucHoan = "Visa ****4242",
                ChuyenBayMoiId = !isRefund ? flightPool[(i + 3) % flightPool.Count].Id : null,
                NgayTao = now.AddDays(-(i + 1)),
                NgayXuLy = status != TrangThaiYeuCau.ChoDuyet ? now.AddDays(-i) : null,
                NguoiXuLyId = status != TrangThaiYeuCau.ChoDuyet ? manager?.Id : null,
                GhiChuXuLy = status == TrangThaiYeuCau.TuChoi ? "Không đủ điều kiện theo chính sách vé." : (status != TrangThaiYeuCau.ChoDuyet ? "Đã kiểm tra điều kiện vé." : null)
            });
        }
        db.YeuCauDoiHoans.AddRange(reqs);

        // --- Audit logs ---
        var audits = new List<NhatKyHoatDong>();
        for (int i = 0; i < 60; i++)
        {
            var acc = accounts[i % accounts.Length];
            var isFail = i % 17 == 16;
            audits.Add(new NhatKyHoatDong
            {
                MaNhatKy = $"LOG-{20261101:00000000}-{(284 - i):0000}",
                TaiKhoanId = acc.Id,
                TenNguoiDung = acc.HoTen,
                VaiTro = acc.VaiTro.ToString(),
                HanhDong = (i % 6) switch { 0 => "Cập nhật cấu hình", 1 => "Xuất vé điện tử", 2 => "Xác nhận thanh toán", 3 => "Tạo đặt chỗ", 4 => "Đăng nhập hệ thống", _ => "Xử lý yêu cầu đổi/hoàn" },
                DoiTuong = (i % 6) switch { 0 => $"CFG-{100 + i}", 1 => bookings[i % bookings.Count].MaDatVe, 2 => payments.Count > 0 ? (payments[i % payments.Count].MaGiaoDich ?? "TX") : "TX", 3 => bookings[i % bookings.Count].MaDatVe, 4 => acc.Email, _ => reqs.Count > 0 ? reqs[i % reqs.Count].MaYeuCau : "RF" },
                KetQua = isFail ? KetQuaNhatKy.ThatBai : KetQuaNhatKy.ThanhCong,
                ChiTiet = isFail ? "Thao tác bị từ chối do không đủ quyền hoặc dữ liệu không hợp lệ." : "Thao tác hoàn tất.",
                DiaChiIp = $"10.10.1.{20 + (i % 30)}",
                ThoiGian = now.AddMinutes(-(i * 11))
            });
        }
        db.NhatKyHoatDongs.AddRange(audits);

        await db.SaveChangesAsync(ct);
    }

    private static readonly (string Name, string Email, string Phone, string Nat, string? Passport, DateOnly Dob)[] ExpandedProfiles =
    [
        ("Nguyễn Minh Anh", "minhanh@example.com", "0912345678", "Việt Nam", "079098001234", new DateOnly(1998, 8, 15)),
        ("Trần Mai Linh", "linh.tran@example.com", "0987654321", "Việt Nam", "079099005678", new DateOnly(1995, 3, 22)),
        ("Đỗ Đức Nam", "nam.user@example.com", "0900001122", "Việt Nam", "079097009999", new DateOnly(1992, 12, 1)),
        ("Lê Quốc Bảo", "bao.le@example.com", "0911223344", "Việt Nam", "079094002104", new DateOnly(2000, 5, 10)),
        ("Phạm Thu Hà", "ha.pham@example.com", "0933445566", "Việt Nam", "079096001111", new DateOnly(1997, 7, 7)),
        ("Trần Bảo Ngọc", "baongoc@example.com", "0944556677", "Việt Nam", "079095002222", new DateOnly(1999, 1, 19)),
        ("Phạm Hải Đăng", "haidang@example.com", "0955667788", "Việt Nam", "079094003333", new DateOnly(1996, 11, 30)),
        ("Đặng Thu Hà", "thuha@example.com", "0966778899", "Việt Nam", "079093004444", new DateOnly(1994, 4, 25)),
        ("Hoàng Tuấn Kiệt", "tuankiet@example.com", "0977889900", "Việt Nam", "079092005555", new DateOnly(1993, 9, 9)),
        ("Phạm Hoài An", "hoaian@example.com", "0988990011", "Việt Nam", "079091006666", new DateOnly(2001, 6, 14)),
        ("Vũ Thanh Tâm", "thanhtam@example.com", "0911002200", "Việt Nam", "079090007777", new DateOnly(1990, 2, 28)),
        ("Ngô Gia Hân", "giahan@example.com", "0922003300", "Việt Nam", "079089008888", new DateOnly(2002, 10, 5)),
        ("Bùi Quang Huy", "quanghuy.bui@example.com", "0903112233", "Việt Nam", "079091008101", new DateOnly(1991, 4, 12)),
        ("Đinh Thị Ngọc Lan", "ngoclan.dinh@example.com", "0904223344", "Việt Nam", "079092008102", new DateOnly(1992, 9, 3)),
        ("Phan Minh Khôi", "minhkhoi.phan@example.com", "0905334455", "Việt Nam", "079095008103", new DateOnly(1995, 1, 25)),
        ("Võ Thảo Vy", "thaovy.vo@example.com", "0906445566", "Việt Nam", "079098008104", new DateOnly(1998, 6, 18)),
        ("Dương Gia Bảo", "giabao.duong@example.com", "0907556677", "Việt Nam", "079094008105", new DateOnly(1994, 11, 8)),
        ("Lý Hoàng Yến", "hoangyen.ly@example.com", "0908667788", "Việt Nam", "079097008106", new DateOnly(1997, 3, 14)),
        ("Hồ Đức Anh", "ducanh.ho@example.com", "0909778899", "Việt Nam", "079093008107", new DateOnly(1993, 7, 29)),
        ("Tạ Phương Thảo", "phuongthao.ta@example.com", "0913889900", "Việt Nam", "079096008108", new DateOnly(1996, 12, 6)),
        ("Trương Nhật Minh", "nhatminh.truong@example.com", "0914990011", "Việt Nam", "079090008109", new DateOnly(1990, 5, 22)),
        ("Mai Khánh Linh", "khanhlinh.mai@example.com", "0915101112", "Việt Nam", "079099008110", new DateOnly(1999, 8, 9)),
        ("Lâm Văn Toàn", "vantoan.lam@example.com", "0916212223", "Việt Nam", "079088008111", new DateOnly(1988, 2, 17)),
        ("Châu Bích Ngọc", "bichngoc.chau@example.com", "0917323334", "Việt Nam", "079091008112", new DateOnly(1991, 10, 30)),
        ("Tô Quốc Việt", "quocviet.to@example.com", "0918434445", "Việt Nam", "079094008113", new DateOnly(1994, 4, 4)),
        ("Đoàn Thùy Trang", "thuytrang.doan@example.com", "0919545556", "Việt Nam", "079097008114", new DateOnly(1997, 9, 11)),
        ("Cao Tuấn Anh", "tuananh.cao@example.com", "0923656667", "Việt Nam", "079092008115", new DateOnly(1992, 1, 16)),
        ("Huỳnh Ngọc Trâm", "ngoctram.huynh@example.com", "0924767778", "Việt Nam", "079095008116", new DateOnly(1995, 6, 27)),
        ("Kiều Minh Tuấn", "minhtuan.kieu@example.com", "0925878889", "Việt Nam", "079089008117", new DateOnly(1989, 11, 19)),
        ("Lưu Kim Chi", "kimchi.luu@example.com", "0926989990", "Việt Nam", "079096008118", new DateOnly(1996, 3, 2)),
        ("Lê Thị Hải Yến", "haiyen.le@example.com", "0931123456", "Việt Nam", "079093008119", new DateOnly(1993, 7, 15)),
        ("Nguyễn Trọng Nghĩa", "trongnghia.nguyen@example.com", "0932234567", "Việt Nam", "079090008120", new DateOnly(1990, 12, 23)),
        ("Phạm Gia Linh", "gialinh.pham@example.com", "0935345678", "Việt Nam", "079098008121", new DateOnly(1998, 5, 7)),
        ("Vũ Hoàng Long", "hoanglong.vu@example.com", "0936456789", "Việt Nam", "079091008122", new DateOnly(1991, 8, 28)),
        ("Trần Thanh Tùng", "thanhtung.tran@example.com", "0937567890", "Việt Nam", "079087008123", new DateOnly(1987, 10, 14)),
        ("Ngô Phương Anh", "phuonganh.ngo@example.com", "0938678901", "Việt Nam", "079099008124", new DateOnly(1999, 2, 11)),
    ];

    private static async Task EnsureExpandedFleetAndCatalogAsync(AppDbContext db, DateTimeOffset now, CancellationToken ct)
    {
        // Đảm bảo đội bay 16 tàu để xếp ~20 chuyến/ngày không chồng lấn giờ.
        var existingAircraftCodes = (await db.MayBays.Select(x => x.MaMayBay).ToListAsync(ct))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var extraFleet = new[]
        {
            M("VN-A321N", "Airbus A321neo", 203),
            M("VN-B789", "Boeing 787-9 Dreamliner", 274),
            M("VJ-A321", "Airbus A321", 220),
            M("VJ-A330", "Airbus A330-300", 377),
            M("QH-A321", "Airbus A321neo", 198),
            M("QH-A320", "Airbus A320", 176),
            M("BL-A320N", "Airbus A320neo", 186),
            M("VU-A321N", "Airbus A321neo", 220),
        };
        foreach (var plane in extraFleet)
        {
            if (existingAircraftCodes.Add(plane.MaMayBay))
                db.MayBays.Add(plane);
        }

        // Bổ sung khách hàng & hành khách theo khóa tự nhiên (Email / Họ tên) để đủ 36 người.
        var existingEmails = (await db.KhachHangs.Select(x => x.Email.ToLower()).ToListAsync(ct))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var existingPaxNames = (await db.HanhKhachs.Select(x => x.HoTen.ToUpper()).ToListAsync(ct))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var existingPassports = (await db.HanhKhachs.Where(x => x.SoHoChieu != null && x.SoHoChieu != "").Select(x => x.SoHoChieu!).ToListAsync(ct))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var p in ExpandedProfiles)
        {
            if (existingEmails.Add(p.Email.ToLowerInvariant()))
                db.KhachHangs.Add(K(p.Name, p.Email, p.Phone, now));
            var upperName = p.Name.ToUpperInvariant();
            var hasPassport = !string.IsNullOrWhiteSpace(p.Passport) && existingPassports.Contains(p.Passport);
            if (!hasPassport && existingPaxNames.Add(upperName))
            {
                if (!string.IsNullOrWhiteSpace(p.Passport)) existingPassports.Add(p.Passport);
                db.HanhKhachs.Add(new HanhKhach { HoTen = upperName, QuocTich = p.Nat, SoHoChieu = p.Passport, NgaySinh = p.Dob });
            }
        }

        // Đảm bảo 5 mã khuyến mãi thực tế nếu chưa tồn tại.
        var existingPromos = (await db.KhuyenMais.Select(x => x.Ma.ToUpper()).ToListAsync(ct))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var seedYear = now.ToOffset(Vn).Year;
        var promos = new[]
        {
            new KhuyenMai { Ma = "AERO50", Ten = "Ưu đãi đặt vé trực tuyến", DonToiThieu = 1_200_000m, GiamToiDa = 150_000m, PhanTramGiam = 5, TuNgay = new DateOnly(seedYear - 2, 1, 1), DenNgay = new DateOnly(seedYear + 1, 12, 31) },
            new KhuyenMai { Ma = "SUMMER26", Ten = "Chào hè rực rỡ biển đảo", DonToiThieu = 2_000_000m, GiamToiDa = 300_000m, PhanTramGiam = 8, TuNgay = new DateOnly(seedYear - 2, 5, 1), DenNgay = new DateOnly(seedYear + 1, 8, 31) },
            new KhuyenMai { Ma = "TET2026", Ten = "Đón xuân sum vầy nội địa", DonToiThieu = 2_500_000m, GiamToiDa = 350_000m, PhanTramGiam = 10, TuNgay = new DateOnly(seedYear - 2, 1, 1), DenNgay = new DateOnly(seedYear + 1, 2, 28) },
            new KhuyenMai { Ma = "VIPFLY", Ten = "Đặc quyền khách hàng thân thiết", DonToiThieu = 3_500_000m, GiamToiDa = 500_000m, PhanTramGiam = 12, TuNgay = new DateOnly(seedYear - 2, 1, 1), DenNgay = new DateOnly(seedYear + 1, 12, 31) },
            new KhuyenMai { Ma = "FLASH100", Ten = "Giờ vàng săn vé tiết kiệm", DonToiThieu = 1_000_000m, GiamToiDa = 100_000m, PhanTramGiam = null, TuNgay = new DateOnly(seedYear - 2, 1, 1), DenNgay = new DateOnly(seedYear + 1, 12, 31) },
        };
        foreach (var promo in promos)
        {
            if (existingPromos.Add(promo.Ma.ToUpperInvariant()))
                db.KhuyenMais.Add(promo);
        }

        await db.SaveChangesAsync(ct);
    }

    private static decimal ComputeTieredFare(int durationMinutes, string airlineCode, TimeOnly slot, DayOfWeek dayOfWeek, int month, int jitterIndex)
    {
        var baseFare = durationMinutes <= 85 ? 820_000m : durationMinutes <= 110 ? 1_180_000m : 1_520_000m;
        var airlineFactor = airlineCode.ToUpperInvariant() switch
        {
            "VN" => 1.18m,
            "QH" => 1.08m,
            "VU" => 0.96m,
            "BL" => 0.92m,
            "VJ" => 0.85m,
            _ => 1.00m
        };
        var hour = slot.Hour + slot.Minute / 60m;
        var slotFactor = (hour < 6.5m || hour >= 20.5m) ? 0.88m
            : ((hour >= 7.5m && hour <= 10.0m) || (hour >= 16.5m && hour <= 19.5m)) ? 1.14m
            : 1.00m;
        var weekendFactor = dayOfWeek is DayOfWeek.Friday or DayOfWeek.Saturday or DayOfWeek.Sunday ? 1.10m : 1.00m;
        var peakMonthFactor = month is 1 or 2 or 4 or 6 or 7 or 12 ? 1.08m : 1.00m;
        var jitter = (jitterIndex % 4 - 1) * 30_000m;
        var raw = baseFare * airlineFactor * slotFactor * weekendFactor * peakMonthFactor + jitter;
        return Math.Max(690_000m, decimal.Round(raw / 10_000m, 0, MidpointRounding.AwayFromZero) * 10_000m);
    }

    private static async Task<int> AddMissingFlightsAsync(AppDbContext db, DateTimeOffset now, CancellationToken ct)
    {
        var firstDay = new DateTimeOffset(now.ToOffset(Vn).Date, Vn);
        var end = firstDay.AddDays(45);
        var routes = await db.TuyenBays.AsNoTracking()
            .Where(r => r.DangKhaiThac && r.SanBayDi.DangHoatDong && r.SanBayDen.DangHoatDong)
            .OrderBy(r => r.Id)
            .Select(r => new DemoRoute(r.Id, r.ThoiLuongDuKienPhut ?? 95, r.SanBayDi.MaSanBay, r.SanBayDen.MaSanBay))
            .ToArrayAsync(ct);
        var airlines = await db.HangHangKhongS.AsNoTracking().Where(h => h.DangHoatDong)
            .OrderBy(h => h.Id).ToArrayAsync(ct);
        var aircraft = await db.MayBays.AsNoTracking().Where(m => m.DangHoatDong && m.SoGhe > 1)
            .OrderBy(m => m.Id).ToArrayAsync(ct);
        if (routes.Length == 0 || airlines.Length == 0 || aircraft.Length == 0)
            return 0;

        var existing = await db.ChuyenBays.AsNoTracking()
            .Where(c => c.GioHaCanh > firstDay.ToUniversalTime() && c.GioKhoiHanh < end.AddDays(1).ToUniversalTime())
            .ToListAsync(ct);
        // Ngày đã có lịch được giữ nguyên kể cả khi nhân viên hủy hết chuyến trong ngày.
        var covered = existing.Select(c => (c.TuyenBayId, c.GioKhoiHanh.ToOffset(Vn).Date)).ToHashSet();
        var dailyCounts = existing.GroupBy(c => c.GioKhoiHanh.ToOffset(Vn).Date)
            .ToDictionary(g => g.Key, g => g.Count());
        var flightNumbers = existing.Select(c => (c.SoHieu, c.GioKhoiHanh)).ToHashSet();
        var occupied = aircraft.ToDictionary(plane => plane.Id, plane => existing.Where(c => c.MayBayId == plane.Id
            && c.TrangThai != TrangThaiChuyenBay.BiHuy).Select(c => (Start: c.GioKhoiHanh, End: c.GioHaCanh)).ToList());
        var flights = new List<ChuyenBay>();

        // 16 khung giờ đa dạng trải đều từ sáng sớm đến đêm muộn (05:30 - 21:40).
        var slots = new[]
        {
            new TimeOnly(5, 30), new TimeOnly(6, 15), new TimeOnly(7, 0), new TimeOnly(7, 50),
            new TimeOnly(8, 40), new TimeOnly(9, 35), new TimeOnly(10, 30), new TimeOnly(11, 45),
            new TimeOnly(13, 0), new TimeOnly(14, 15), new TimeOnly(15, 30), new TimeOnly(16, 45),
            new TimeOnly(17, 55), new TimeOnly(19, 10), new TimeOnly(20, 25), new TimeOnly(21, 40)
        };

        // Phân bổ trọng số hãng bay thực tế Việt Nam: VN, VJ, QH, VU, BL.
        var airlineByCode = airlines.ToDictionary(a => a.MaHang.ToUpperInvariant(), a => a);
        var weightedAirlines = new List<HangHangKhong>();
        void AddWeight(string code, int count)
        {
            if (airlineByCode.TryGetValue(code, out var al))
                for (var k = 0; k < count; k++) weightedAirlines.Add(al);
        }
        AddWeight("VN", 5);
        AddWeight("VJ", 5);
        AddWeight("QH", 2);
        AddWeight("VU", 1);
        AddWeight("BL", 1);
        if (weightedAirlines.Count == 0) weightedAirlines.AddRange(airlines);

        var isFullNetwork = routes.Length > 6;
        var majorRoutes = routes.Where(r => r.IsMajor).ToArray();
        var secondaryRoutes = routes.Where(r => !r.IsMajor).ToArray();

        for (var day = firstDay; day < end; day = day.AddDays(1))
        {
            var existingOnDay = dailyCounts.GetValueOrDefault(day.Date, 0);
            if (isFullNetwork && existingOnDay >= 18)
                continue;

            var targetNew = isFullNetwork ? Math.Max(0, 20 - existingOnDay) : int.MaxValue;
            var addedToday = 0;

            var plan = new List<(DemoRoute Route, int Round)>();
            if (!isFullNetwork)
            {
                // Giữ nguyên 4 vòng cho môi trường ít tuyến (test).
                for (var round = 0; round < 4; round++)
                    for (var i = 0; i < routes.Length; i++)
                        plan.Add((routes[i], round));
            }
            else
            {
                // 6 tuyến trục chính: mỗi tuyến 2 chuyến (2 tuyến SGN↔HAN thêm chuyến thứ 3 = 14 chuyến).
                for (var round = 0; round < 3; round++)
                {
                    foreach (var r in majorRoutes)
                    {
                        if (round == 2 && !((r.Origin == "SGN" && r.Destination == "HAN") || (r.Origin == "HAN" && r.Destination == "SGN")))
                            continue;
                        plan.Add((r, round));
                    }
                }
                // Xoay vòng các tuyến du lịch/địa phương để tổng đạt ~20 chuyến/ngày.
                if (secondaryRoutes.Length > 0)
                {
                    var startIdx = day.DayOfYear % secondaryRoutes.Length;
                    for (var k = 0; k < Math.Min(secondaryRoutes.Length, 8); k++)
                    {
                        plan.Add((secondaryRoutes[(startIdx + k) % secondaryRoutes.Length], 0));
                    }
                }
            }

            for (var pIdx = 0; pIdx < plan.Count && addedToday < targetNew; pIdx++)
            {
                var (route, round) = plan[pIdx];
                if (covered.Contains((route.Id, day.Date)) || (!isFullNetwork && round >= 2 && !route.IsMajor))
                    continue;

                var airline = weightedAirlines[(pIdx + round * 3 + day.DayOfYear) % weightedAirlines.Count];
                var code = $"{airline.MaHang}{7000L + route.Id * 4L + round}";
                for (var offset = 0; offset < slots.Length; offset++)
                {
                    var slot = slots[(pIdx + round * 4 + offset + day.DayOfYear) % slots.Length];
                    var jitterMin = isFullNetwork ? ((pIdx + day.DayOfYear) % 3) * 5 : 0;
                    var departure = day.Add(slot.ToTimeSpan()).AddMinutes(jitterMin).ToUniversalTime();
                    var arrival = departure.AddMinutes(route.Duration);
                    if (departure <= now || flightNumbers.Contains((code, departure)))
                        continue;

                    var plane = aircraft.Skip((pIdx + round) % aircraft.Length).Concat(aircraft.Take((pIdx + round) % aircraft.Length))
                        .FirstOrDefault(p => !occupied[p.Id].Any(f => f.Start < arrival && departure < f.End));
                    if (plane is null)
                        continue;

                    var price = isFullNetwork
                        ? ComputeTieredFare(route.Duration, airline.MaHang, slot, day.DayOfWeek, day.Month, pIdx + day.DayOfYear)
                        : (route.Duration <= 90 ? 950_000m : route.Duration <= 110 ? 1_350_000m : 1_650_000m)
                            + round * 150_000m + day.DayOfYear % 5 * 50_000m + pIdx % 4 * 25_000m;

                    var flight = new ChuyenBay
                    {
                        SoHieu = code, TuyenBayId = route.Id, MayBayId = plane.Id, HangHangKhongId = airline.Id,
                        GioKhoiHanh = departure, GioHaCanh = arrival, GiaCoBan = price, TrangThai = TrangThaiChuyenBay.DuKien
                    };
                    var economy = Math.Clamp(plane.SoGhe - 16, 1, plane.SoGhe - 1);
                    flight.HangVes.Add(DemoFare("ECO", "Phổ thông Tiết kiệm", price, economy, 7, 0, 360_000m, 500_000m));
                    flight.HangVes.Add(DemoFare("STD", "Phổ thông Tiêu chuẩn", price + 300_000m, plane.SoGhe - economy, 10, 23, 200_000m, 350_000m));
                    flights.Add(flight);
                    occupied[plane.Id].Add((departure, arrival));
                    flightNumbers.Add((code, departure));
                    addedToday++;
                    break;
                }
            }
        }

        if (flights.Count == 0) return 0;
        db.ChuyenBays.AddRange(flights);
        await db.SaveChangesAsync(ct);
        return flights.Count;
    }

    private static async Task EnsureObjectiveRevenueDatasetAsync(AppDbContext db, DateTimeOffset now, CancellationToken ct)
    {
        const string markerKey = "seed.objective_revenue_2026_v2";
        if (await db.CauHinhHeThongs.AnyAsync(c => c.Khoa == markerKey, ct))
            return;

        var routes = await db.TuyenBays.AsNoTracking()
            .Include(r => r.SanBayDi).Include(r => r.SanBayDen)
            .Where(r => r.DangKhaiThac)
            .OrderBy(r => r.Id)
            .ToArrayAsync(ct);
        var airlines = await db.HangHangKhongS.AsNoTracking()
            .Where(h => h.DangHoatDong)
            .OrderBy(h => h.Id)
            .ToArrayAsync(ct);
        var aircraft = await db.MayBays.AsNoTracking()
            .Where(m => m.DangHoatDong && m.SoGhe >= 60)
            .OrderBy(m => m.Id)
            .ToArrayAsync(ct);
        var customers = await db.KhachHangs.AsNoTracking().OrderBy(k => k.Id).ToArrayAsync(ct);
        var passengers = await db.HanhKhachs.AsNoTracking().OrderBy(h => h.Id).ToArrayAsync(ct);
        var promos = await db.KhuyenMais.AsNoTracking().Where(p => !p.DaKhoa).OrderBy(p => p.Ma).ToArrayAsync(ct);

        if (routes.Length < 4 || airlines.Length == 0 || aircraft.Length == 0 || customers.Length == 0 || passengers.Length < 8)
            return;

        var rng = new Random(20261222);
        var nowVn = now.ToOffset(Vn);
        var targetYear = nowVn.Year;
        var staffNames = new[] { "Lê Quốc Long", "Phạm Thanh Hà", "Nguyễn Văn Minh", "Nhân viên quầy vé" };
        var slots = new[]
        {
            new TimeOnly(5, 30), new TimeOnly(6, 15), new TimeOnly(7, 0), new TimeOnly(7, 50),
            new TimeOnly(8, 40), new TimeOnly(9, 35), new TimeOnly(10, 30), new TimeOnly(11, 45),
            new TimeOnly(13, 0), new TimeOnly(14, 15), new TimeOnly(15, 30), new TimeOnly(16, 45),
            new TimeOnly(17, 55), new TimeOnly(19, 10), new TimeOnly(20, 25), new TimeOnly(21, 40)
        };

        // Trọng số hãng bay khách quan theo thị phần nội địa Việt Nam.
        var airlineWeights = airlines.Select(a => a.MaHang.ToUpperInvariant() switch
        {
            "VN" => 35,
            "VJ" => 34,
            "QH" => 15,
            "VU" => 9,
            "BL" => 7,
            _ => 8
        }).ToArray();

        HangHangKhong PickAirline()
        {
            var total = airlineWeights.Sum();
            var roll = rng.Next(total);
            var acc = 0;
            for (var i = 0; i < airlines.Length; i++)
            {
                acc += airlineWeights[i];
                if (roll < acc) return airlines[i];
            }
            return airlines[0];
        }

        // Trọng số tuyến bay biến đổi theo quý để phản ánh đúng mùa vụ du lịch & Tết Việt Nam.
        int RouteWeight(TuyenBay r, int month)
        {
            var di = r.SanBayDi.MaSanBay;
            var den = r.SanBayDen.MaSanBay;
            var isTrunk = (di is "SGN" or "HAN") && (den is "SGN" or "HAN");
            var isDad = (di is "SGN" or "HAN" && den == "DAD") || (di == "DAD" && den is "SGN" or "HAN");
            var isBeach = den is "PQC" or "CXR" || di is "PQC" or "CXR";
            var isTetHome = den is "VII" or "HUI" or "HPH" || di is "VII" or "HUI" or "HPH";
            var isDaLat = den == "DLI" || di == "DLI";
            var quarter = (month - 1) / 3 + 1;

            if (isTrunk) return quarter is 1 or 4 ? 32 : 24;
            if (isDad) return quarter is 2 or 3 ? 26 : 16;
            if (isBeach) return quarter == 2 ? 22 : quarter == 3 ? 24 : 9;
            if (isTetHome) return quarter == 1 ? 18 : 6;
            if (isDaLat) return quarter == 4 ? 19 : quarter == 1 ? 12 : 8;
            return 5;
        }

        TuyenBay PickRoute(int month)
        {
            var weights = routes.Select(r => RouteWeight(r, month)).ToArray();
            var total = weights.Sum();
            var roll = rng.Next(total);
            var acc = 0;
            for (var i = 0; i < routes.Length; i++)
            {
                acc += weights[i];
                if (roll < acc) return routes[i];
            }
            return routes[0];
        }

        decimal SeasonFactor(int month) => month switch
        {
            1 => 1.32m,
            2 => 1.38m,
            3 => 0.84m,
            4 => 1.12m,
            5 => 1.18m,
            6 => 1.30m,
            7 => 1.34m,
            8 => 1.08m,
            9 => 0.82m,
            10 => 0.96m,
            11 => 1.06m,
            _ => 1.38m
        };

        var existingFlightNumbers = (await db.ChuyenBays.AsNoTracking()
            .Select(c => new { c.SoHieu, c.GioKhoiHanh }).ToListAsync(ct))
            .Select(x => (x.SoHieu, x.GioKhoiHanh)).ToHashSet();
        var existingBookingCodes = (await db.DatVes.AsNoTracking().Select(b => b.MaDatVe).ToListAsync(ct))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var existingTicketCodes = (await db.Ves.AsNoTracking().Select(v => v.MaVe).ToListAsync(ct))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var flightSeq = 0;
        var bookingSeq = 0;
        var ticketSeq = 0;
        var txSeq = 0;
        var rfSeq = 0;

        var usedSeatsByFlight = new Dictionary<ChuyenBay, HashSet<string>>();
        var usedPaxByFlight = new Dictionary<ChuyenBay, HashSet<int>>();
        var newFlights = new List<ChuyenBay>();
        var newBookings = new List<DatVe>();
        var newTickets = new List<Ve>();
        var newPayments = new List<ThanhToan>();
        var newRefunds = new List<HoanTien>();
        var newHistories = new List<LichSuDatVe>();

        var seatLetters = new[] { 'A', 'B', 'C', 'D', 'E', 'F' };

        string AllocateSeat(ChuyenBay fl)
        {
            if (!usedSeatsByFlight.TryGetValue(fl, out var set))
                usedSeatsByFlight[fl] = set = new HashSet<string>(StringComparer.Ordinal);
            for (var row = 1; row <= 32; row++)
            {
                foreach (var letter in seatLetters)
                {
                    var code = $"{row}{letter}";
                    if (set.Add(code)) return code;
                }
            }
            return $"Z{set.Count}";
        }

        HanhKhach? AllocatePassenger(ChuyenBay fl)
        {
            if (!usedPaxByFlight.TryGetValue(fl, out var set))
                usedPaxByFlight[fl] = set = new HashSet<int>();
            var start = rng.Next(passengers.Length);
            for (var i = 0; i < passengers.Length; i++)
            {
                var p = passengers[(start + i) % passengers.Length];
                if (set.Add(p.Id)) return p;
            }
            return null;
        }

        var years = new[] { targetYear - 2, targetYear - 1, targetYear };
        foreach (var year in years)
        {
            var isCurrentYear = year == targetYear;
            var baseMonthlyOrders = year == targetYear - 2 ? 36 : year == targetYear - 1 ? 44 : 58;

            for (var month = 1; month <= 12; month++)
            {
                var daysInMonth = DateTime.DaysInMonth(year, month);
                var ordersThisMonth = (int)Math.Round(baseMonthlyOrders * SeasonFactor(month), MidpointRounding.AwayFromZero);
                var maxDay = (isCurrentYear && month == nowVn.Month) ? Math.Max(1, nowVn.Day) : daysInMonth;

                // Tạo một cụm chuyến bay đại diện cho tháng này để phân bổ đặt chỗ đa dạng hãng/tuyến/khung giờ.
                var monthFlights = new List<ChuyenBay>();
                var flightsToBuild = isCurrentYear ? 24 : 16;
                for (var fi = 0; fi < flightsToBuild; fi++)
                {
                    var route = PickRoute(month);
                    var al = PickAirline();
                    var ac = aircraft[(fi + month + year) % aircraft.Length];
                    var slot = slots[(fi * 3 + month) % slots.Length];
                    var fDay = Math.Clamp((fi * daysInMonth / flightsToBuild) + 1, 1, daysInMonth);
                    var depVn = new DateTimeOffset(year, month, fDay, slot.Hour, slot.Minute, 0, Vn);
                    var depUtc = depVn.ToUniversalTime();
                    var arrUtc = depUtc.AddMinutes(route.ThoiLuongDuKienPhut ?? 95);
                    flightSeq++;
                    var soHieu = $"{al.MaHang}{3000 + (flightSeq % 6500)}";
                    while (!existingFlightNumbers.Add((soHieu, depUtc)))
                    {
                        flightSeq++;
                        soHieu = $"{al.MaHang}{3000 + (flightSeq % 6500)}";
                    }

                    var basePrice = ComputeTieredFare(route.ThoiLuongDuKienPhut ?? 95, al.MaHang, slot, depVn.DayOfWeek, month, fi);
                    var flStatus = depUtc < now.AddHours(-3) ? TrangThaiChuyenBay.HoanTat
                        : depUtc < now ? TrangThaiChuyenBay.DangBay
                        : TrangThaiChuyenBay.DuKien;
                    var fl = new ChuyenBay
                    {
                        SoHieu = soHieu,
                        TuyenBayId = route.Id,
                        MayBayId = ac.Id,
                        HangHangKhongId = al.Id,
                        GioKhoiHanh = depUtc,
                        GioHaCanh = arrUtc,
                        GiaCoBan = basePrice,
                        TrangThai = flStatus
                    };
                    monthFlights.Add(fl);
                    newFlights.Add(fl);
                }

                // Tạo các đơn đặt vé rải đều từng ngày trong tháng (đảm bảo T1..T12 đều có dữ liệu theo ngày).
                for (var oi = 0; oi < ordersThisMonth; oi++)
                {
                    var bDay = isCurrentYear
                        ? (oi < maxDay ? oi + 1 : rng.Next(1, maxDay + 1))
                        : rng.Next(1, maxDay + 1);
                    var bHour = rng.Next(6, 22);
                    var bMinute = rng.Next(0, 60);
                    var bookedVn = new DateTimeOffset(year, month, bDay, bHour, bMinute, 0, Vn);
                    if (isCurrentYear && month == nowVn.Month && bookedVn > nowVn.AddMinutes(-30))
                        bookedVn = nowVn.AddMinutes(-rng.Next(45, 240));
                    var bookedUtc = bookedVn.ToUniversalTime();

                    var fl = monthFlights[rng.Next(monthFlights.Count)];
                    var airlineCode = airlines.First(a => a.Id == fl.HangHangKhongId).MaHang.ToUpperInvariant();
                    var paxCount = rng.Next(100) switch { < 52 => 1, < 85 => 2, _ => 3 };

                    var selectedPax = new List<HanhKhach>(paxCount);
                    for (var pk = 0; pk < paxCount; pk++)
                    {
                        var p = AllocatePassenger(fl);
                        if (p is not null) selectedPax.Add(p);
                    }
                    if (selectedPax.Count == 0) continue;

                    var cust = customers[rng.Next(customers.Length)];
                    var isCancelled = rng.Next(100) < 5;
                    var isExpired = !isCancelled && rng.Next(100) < 2;
                    var isConfirmed = !isCancelled && !isExpired;

                    var bizChance = airlineCode switch { "VN" => 24, "QH" => 16, "VU" => 10, "BL" => 8, _ => 7 };
                    var isBiz = rng.Next(100) < bizChance;
                    var farePerPax = isBiz
                        ? decimal.Round(fl.GiaCoBan * 1.95m / 10_000m, 0, MidpointRounding.AwayFromZero) * 10_000m
                        : fl.GiaCoBan;
                    var taxPerPax = 380_000m;
                    var feePerPax = 70_000m;
                    var bagPerPax = isBiz ? 0m : (rng.Next(100) < 38 ? 250_000m : 0m);
                    var subTotal = (farePerPax + taxPerPax + feePerPax + bagPerPax) * selectedPax.Count;

                    string? promoCode = null;
                    decimal discount = 0m;
                    if (isConfirmed && promos.Length > 0 && rng.Next(100) < 22)
                    {
                        var eligible = promos.Where(pr => subTotal >= pr.DonToiThieu).ToArray();
                        if (eligible.Length > 0)
                        {
                            var pr = eligible[rng.Next(eligible.Length)];
                            promoCode = pr.Ma;
                            discount = pr.PhanTramGiam is > 0
                                ? Math.Min(pr.GiamToiDa, decimal.Round(subTotal * pr.PhanTramGiam.Value / 100m / 1000m, 0, MidpointRounding.AwayFromZero) * 1000m)
                                : Math.Min(pr.GiamToiDa, subTotal * 0.2m);
                        }
                    }
                    var total = Math.Max(100_000m, subTotal - discount);

                    bookingSeq++;
                    var maDatVe = $"RV{year % 100:D2}{month:D2}{bookingSeq:D4}";
                    while (!existingBookingCodes.Add(maDatVe))
                    {
                        bookingSeq++;
                        maDatVe = $"RV{year % 100:D2}{month:D2}{bookingSeq:D4}";
                    }

                    var settledUtc = bookedUtc.AddMinutes(rng.Next(2, 18));
                    var booking = new DatVe
                    {
                        MaDatVe = maDatVe,
                        KhachHangId = cust.Id,
                        NgayDat = bookedUtc,
                        HetHanGiuCho = bookedUtc.AddMinutes(15),
                        NgayXacNhan = isConfirmed ? settledUtc : null,
                        TrangThai = isConfirmed ? TrangThaiDatVe.DaXacNhan : isCancelled ? TrangThaiDatVe.DaHuy : TrangThaiDatVe.HetHan,
                        TongTien = total,
                        DonViTienTe = "VND",
                        ThuePhi = taxPerPax * selectedPax.Count,
                        PhiDichVu = feePerPax * selectedPax.Count,
                        PhiHanhLy = bagPerPax * selectedPax.Count,
                        MaKhuyenMai = promoCode,
                        GiamGia = discount,
                        EmailLienHe = cust.Email,
                        SoDienThoaiLienHe = cust.SoDienThoai,
                        TenLienHe = cust.HoTen
                    };
                    newBookings.Add(booking);

                    foreach (var p in selectedPax)
                    {
                        ticketSeq++;
                        var maVe = isConfirmed ? $"738{year % 100:D2}{ticketSeq:D8}" : $"RVC{year % 100:D2}{ticketSeq:D7}";
                        while (!existingTicketCodes.Add(maVe))
                        {
                            ticketSeq++;
                            maVe = $"738{year % 100:D2}{ticketSeq:D8}";
                        }
                        var ve = new Ve
                        {
                            MaVe = maVe,
                            ChuyenBay = fl,
                            DatVe = booking,
                            HanhKhachId = p.Id,
                            SoGhe = isConfirmed ? AllocateSeat(fl) : "",
                            HangVe = isBiz ? "Thương gia" : "Phổ thông",
                            GiaVe = farePerPax,
                            ThuePhi = taxPerPax,
                            PhiDichVu = feePerPax,
                            PhiHanhLy = bagPerPax,
                            TrangThai = isConfirmed ? TrangThaiVe.DaPhatHanh : TrangThaiVe.DaHuy,
                            NgayPhatHanh = isConfirmed ? settledUtc : null,
                            HanhLyXachTayKg = isBiz ? 18 : 7,
                            HanhLyKyGuiKg = isBiz ? 32 : (bagPerPax > 0 ? 20 : 0),
                            PhiDoi = isBiz ? 150_000m : 360_000m,
                            PhiHoan = isBiz ? 250_000m : 500_000m
                        };
                        newTickets.Add(ve);
                    }

                    if (!isConfirmed) continue;

                    var payRoll = rng.Next(100);
                    var method = payRoll < 46 ? PhuongThucThanhToan.TheNganHang
                        : payRoll < 85 ? PhuongThucThanhToan.ChuyenKhoan
                        : PhuongThucThanhToan.TienMat;
                    var provider = method switch
                    {
                        PhuongThucThanhToan.TheNganHang => rng.Next(2) == 0 ? "Sandbox Visa" : "VNPay Card",
                        PhuongThucThanhToan.ChuyenKhoan => VietQr.Provider,
                        _ => "QuayVe"
                    };

                    txSeq++;
                    var payment = new ThanhToan
                    {
                        DatVe = booking,
                        SoTien = total,
                        DonViTienTe = "VND",
                        PhuongThuc = method,
                        NhaCungCap = provider,
                        TrangThai = TrangThaiThanhToan.ThanhCong,
                        MaGiaoDich = $"RVTX-{year}-{txSeq:D6}",
                        NgayTao = bookedUtc,
                        NgayHoanTat = settledUtc
                    };
                    newPayments.Add(payment);

                    if (method == PhuongThucThanhToan.TienMat)
                    {
                        newHistories.Add(new LichSuDatVe
                        {
                            DatVe = booking,
                            HanhDong = "ThuTienTaiQuay",
                            TrangThaiTruoc = "ChoThanhToan",
                            TrangThaiSau = "DaXacNhan",
                            LyDo = "Thu tiền mặt trực tiếp tại quầy vé",
                            NguoiThucHien = staffNames[rng.Next(staffNames.Length)],
                            ThoiDiem = settledUtc
                        });
                    }
                    else if (method == PhuongThucThanhToan.ChuyenKhoan)
                    {
                        newHistories.Add(new LichSuDatVe
                        {
                            DatVe = booking,
                            HanhDong = "DoiSoatThuVietQR",
                            TrangThaiTruoc = "ChoThanhToan",
                            TrangThaiSau = "DaXacNhan",
                            LyDo = "Đối soát sao kê chuyển khoản VietQR",
                            NguoiThucHien = staffNames[rng.Next(staffNames.Length)],
                            ThoiDiem = settledUtc.AddMinutes(5)
                        });
                    }

                    // ~7% đơn thành công phát sinh hoàn vé thực tế.
                    if (rng.Next(100) < 7)
                    {
                        var refundFee = (isBiz ? 250_000m : 500_000m) + 70_000m;
                        var refundAmount = total - refundFee;
                        if (refundAmount > 100_000m)
                        {
                            var refundAt = settledUtc.AddDays(rng.Next(1, 4));
                            if (refundAt > now) refundAt = now.AddMinutes(-15);
                            if (refundAt >= settledUtc)
                            {
                                rfSeq++;
                                newRefunds.Add(new HoanTien
                                {
                                    ThanhToan = payment,
                                    SoTien = refundAmount,
                                    DonViTienTe = "VND",
                                    NhaCungCap = provider,
                                    MaGiaoDich = $"RVRF-{year}-{rfSeq:D6}",
                                    LyDo = "Khách hàng thay đổi kế hoạch bay",
                                    TrangThai = TrangThaiHoanTien.ThanhCong,
                                    NgayTao = refundAt.AddMinutes(-30),
                                    NgayHoanTat = refundAt
                                });
                            }
                        }
                    }
                }
            }
        }

        if (newFlights.Count > 0)
        {
            db.ChuyenBays.AddRange(newFlights);
            db.DatVes.AddRange(newBookings);
            db.Ves.AddRange(newTickets);
            db.ThanhToans.AddRange(newPayments);
            db.HoanTiens.AddRange(newRefunds);
            db.LichSuDatVes.AddRange(newHistories);
        }

        db.CauHinhHeThongs.Add(C(
            markerKey,
            "done",
            "Seed",
            "Dữ liệu doanh thu khách quan T1-T12 cho 3 năm (2024-2026) và lịch bay mở rộng",
            now));

        await db.SaveChangesAsync(ct);
    }

    private sealed record DemoRoute(int Id, int Duration, string Origin, string Destination)
    {
        public bool IsMajor => (Origin is "SGN" or "HAN" or "DAD") && (Destination is "SGN" or "HAN" or "DAD");
    }

    private static HangVe DemoFare(string code, string name, decimal price, int seats, int cabin, int checkedBaggage,
        decimal change, decimal refund) => new()
        {
            MaHang = code, TenHang = name, NhomHang = "Phổ thông", GiaCoBan = price, SoGhe = seats,
            HanhLyXachTayKg = cabin, HanhLyKyGuiKg = checkedBaggage, PhiDoi = change, PhiHoan = refund, DangMoBan = true
        };

    private static SanBay A(string ma, string ten, string tp, string qg) => new()
        { MaSanBay = ma, TenSanBay = ten, ThanhPho = tp, QuocGia = qg };
    private static HangHangKhong H(string ma, string ten, string? icao) => new()
        { MaHang = ma, TenHang = ten, MaIcao = icao, QuocGia = "Việt Nam", DangHoatDong = true };
    private static MayBay M(string ma, string ten, int ghe) => new()
        { MaMayBay = ma, TenMayBay = ten, HangSanXuat = ten.Split(' ')[0], SoGhe = ghe, DangHoatDong = true };
    private static CauHinhHeThong C(string khoa, string gt, string nhom, string? moTa, DateTimeOffset t) => new()
        { Khoa = khoa, GiaTri = gt, Nhom = nhom, MoTa = moTa, NgayCapNhat = t, NguoiCapNhat = "seed" };
    private static TaiKhoan TK(string user, string email, string name, VaiTro role, string? maNv, TrangThaiTaiKhoan st, DateTimeOffset t) => new()
        { TenDangNhap = user, MatKhauHash = PasswordHelper.Hash("123456"), HoTen = name, Email = email, VaiTro = role, TrangThai = st, MaNhanSu = maNv, NgayTao = t, LanDangNhapCuoi = t };
    private static KhachHang K(string name, string email, string phone, DateTimeOffset t) => new()
        { HoTen = name, Email = email, SoDienThoai = phone, NgayTao = t };
}
