namespace AirlineTicketing.Domain;

/// <summary>
/// Quy tắc bố trí sơ đồ ghế tàu bay và xác định ghế hạng Thương gia (Business).
/// Tàu bay cũ (GheThuongGia == null) mặc định 5 hàng đầu là hạng Thương gia với giá 200% hạng Phổ thông.
/// </summary>
public static class AircraftSeatLayout
{
    public const int SeatsPerRow = 6;
    public const int DefaultBusinessRows = 5;
    public const decimal BusinessFareMultiplier = 2.0m;

    public static readonly char[] SeatLetters = ['A', 'B', 'C', 'D', 'E', 'F'];

    public static int RowCount(int totalSeats) =>
        totalSeats <= 0 ? 0 : (int)Math.Ceiling(totalSeats / (double)SeatsPerRow);

    public static IReadOnlyList<string> GenerateAllSeatCodes(int totalSeats)
    {
        if (totalSeats <= 0) return Array.Empty<string>();
        var list = new List<string>(totalSeats);
        var rows = RowCount(totalSeats);
        for (var row = 1; row <= rows; row++)
        {
            for (var col = 0; col < SeatsPerRow; col++)
            {
                if ((row - 1) * SeatsPerRow + col >= totalSeats) break;
                list.Add($"{row}{SeatLetters[col]}");
            }
        }

        return list;
    }

    public static HashSet<string> DefaultBusinessSeats(int totalSeats, int rows = DefaultBusinessRows)
    {
        var result = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (totalSeats <= 0 || rows <= 0) return result;

        var maxRows = Math.Min(rows, RowCount(totalSeats));
        for (var row = 1; row <= maxRows; row++)
        {
            for (var col = 0; col < SeatsPerRow; col++)
            {
                if ((row - 1) * SeatsPerRow + col >= totalSeats) break;
                result.Add($"{row}{SeatLetters[col]}");
            }
        }

        return result;
    }

    public static HashSet<string> ParseBusinessSeats(string? raw, int totalSeats)
    {
        if (totalSeats <= 0) return new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (raw is null) return DefaultBusinessSeats(totalSeats);

        var valid = new HashSet<string>(GenerateAllSeatCodes(totalSeats), StringComparer.OrdinalIgnoreCase);
        var result = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var token in raw.Split([',', ';', ' ', '\r', '\n', '\t'], StringSplitOptions.RemoveEmptyEntries))
        {
            var code = token.Trim().ToUpperInvariant();
            if (valid.Contains(code))
            {
                result.Add(code);
            }
        }

        return result;
    }

    public static string SerializeBusinessSeats(IEnumerable<string> seats, int totalSeats)
    {
        if (totalSeats <= 0) return string.Empty;
        var validOrder = GenerateAllSeatCodes(totalSeats);
        var picked = new HashSet<string>(
            seats.Where(s => !string.IsNullOrWhiteSpace(s)).Select(s => s.Trim().ToUpperInvariant()),
            StringComparer.OrdinalIgnoreCase);
        return string.Join(",", validOrder.Where(picked.Contains));
    }

    public static string NormalizeForStorage(string? raw, int totalSeats)
    {
        if (totalSeats <= 0) return string.Empty;
        var parsed = ParseBusinessSeats(raw, totalSeats);
        return SerializeBusinessSeats(parsed, totalSeats);
    }

    public static int CountBusinessSeats(string? raw, int totalSeats) =>
        ParseBusinessSeats(raw, totalSeats).Count;

    public static bool IsBusinessSeat(string? seatCode, string? rawBusinessSeats, int totalSeats) =>
        !string.IsNullOrWhiteSpace(seatCode)
        && ParseBusinessSeats(rawBusinessSeats, totalSeats).Contains(seatCode.Trim());

    public static string SummarizeBusinessSeats(string? raw, int totalSeats)
    {
        var seats = ParseBusinessSeats(raw, totalSeats);
        if (seats.Count == 0) return "0 ghế Thương gia";

        var rows = seats
            .Select(RowNumber)
            .Where(r => r > 0)
            .Distinct()
            .OrderBy(r => r)
            .ToArray();

        if (rows.Length == 0) return $"{seats.Count} ghế Thương gia";

        var isContiguousFullRows = rows[^1] - rows[0] + 1 == rows.Length
            && rows.All(r => SeatLetters.Count(l => seats.Contains($"{r}{l}")) == Math.Min(SeatsPerRow, Math.Max(0, totalSeats - (r - 1) * SeatsPerRow)));

        return isContiguousFullRows
            ? $"{seats.Count} ghế (Hàng {rows[0]}–{rows[^1]})"
            : $"{seats.Count} ghế (tùy chỉnh)";
    }

    public static int RowNumber(string seatCode)
    {
        if (string.IsNullOrWhiteSpace(seatCode)) return 0;
        var digits = new string(seatCode.Trim().TakeWhile(char.IsDigit).ToArray());
        return int.TryParse(digits, out var row) ? row : 0;
    }
}
