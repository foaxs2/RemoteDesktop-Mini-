using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace RemoteDesktop.Controller.SystemOps;

public static partial class ProcessListParser
{
    private static readonly Regex MemoryPattern = MyRegex();

    public static IReadOnlyList<RemoteProcess> Parse(string csv)
    {
        ArgumentNullException.ThrowIfNull(csv);
        if (string.IsNullOrWhiteSpace(csv))
        {
            return Array.Empty<RemoteProcess>();
        }

        List<IReadOnlyList<string>> rows = ParseRows(csv);
        var processes = new List<RemoteProcess>(rows.Count);
        foreach (IReadOnlyList<string> row in rows)
        {
            if (row.Count != 5)
            {
                throw new FormatException($"Dòng tasklist phải có 5 cột nhưng nhận được {row.Count}.");
            }

            if (string.IsNullOrWhiteSpace(row[0]) ||
                !int.TryParse(row[1], NumberStyles.None, CultureInfo.InvariantCulture, out int processId) ||
                processId < 0)
            {
                throw new FormatException("Tên hoặc PID trong CSV tasklist không hợp lệ.");
            }

            processes.Add(new RemoteProcess(row[0], processId, ParseMemory(row[4])));
        }

        return processes;
    }

    private static decimal? ParseMemory(string value)
    {
        string normalized = value.Trim();
        if (normalized.Equals("N/A", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        Match match = MemoryPattern.Match(normalized);
        if (!match.Success ||
            !decimal.TryParse(
                match.Groups["value"].Value.Replace(",", string.Empty, StringComparison.Ordinal),
                NumberStyles.AllowDecimalPoint,
                CultureInfo.InvariantCulture,
                out decimal amount))
        {
            throw new FormatException($"Dung lượng bộ nhớ trong CSV tasklist không hợp lệ: {value}");
        }

        return match.Groups["unit"].Value.ToUpperInvariant() switch
        {
            "K" or "KB" => amount / 1024m,
            "M" or "MB" => amount,
            "G" or "GB" => amount * 1024m,
            _ => throw new FormatException($"Đơn vị bộ nhớ trong CSV tasklist không hỗ trợ: {value}")
        };
    }

    private static List<IReadOnlyList<string>> ParseRows(string csv)
    {
        var rows = new List<IReadOnlyList<string>>();
        var row = new List<string>();
        var field = new StringBuilder();
        bool inQuotes = false;
        bool closedQuote = false;

        for (int i = 0; i < csv.Length; i++)
        {
            char current = csv[i];
            if (inQuotes)
            {
                if (current == '"')
                {
                    if (i + 1 < csv.Length && csv[i + 1] == '"')
                    {
                        field.Append('"');
                        i++;
                    }
                    else
                    {
                        inQuotes = false;
                        closedQuote = true;
                    }
                }
                else
                {
                    field.Append(current);
                }

                continue;
            }

            if (current == ',')
            {
                row.Add(field.ToString());
                field.Clear();
                closedQuote = false;
                continue;
            }

            if (current == '"' && field.Length == 0 && !closedQuote)
            {
                inQuotes = true;
                continue;
            }

            if (current is '\r' or '\n')
            {
                if (current == '\r' && i + 1 < csv.Length && csv[i + 1] == '\n')
                {
                    i++;
                }

                if (field.Length > 0 || row.Count > 0 || closedQuote)
                {
                    row.Add(field.ToString());
                    rows.Add(row);
                }

                row = new List<string>();
                field.Clear();
                closedQuote = false;
                continue;
            }

            if (closedQuote)
            {
                throw new FormatException("CSV tasklist có ký tự không hợp lệ sau dấu ngoặc kép.");
            }

            field.Append(current);
        }

        if (inQuotes)
        {
            throw new FormatException("CSV tasklist có dấu ngoặc kép chưa đóng.");
        }

        if (field.Length > 0 || row.Count > 0 || closedQuote)
        {
            row.Add(field.ToString());
            rows.Add(row);
        }

        return rows;
    }

    [GeneratedRegex(@"^(?<value>\d[\d,]*(?:\.\d+)?)\s*(?<unit>K|KB|M|MB|G|GB)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex MyRegex();
}
