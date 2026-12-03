using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;

namespace AutoDLWatch
{
    internal static class MarketDataCsv
    {
        private const decimal Gibibyte = 1073741824m;
        internal static readonly string[] Columns =
        {
            "地区", "主机名称", "GPU 型号", "单卡价格（元/卡·小时）", "空闲 GPU 数", "总 GPU 数",
            "CPU 型号", "CPU 核数/卡", "内存（GiB/卡）", "显存（GiB）", "地区代码", "主机 ID"
        };

        internal static bool IsNumericColumn(int column)
        {
            return (column >= 3 && column <= 5) || (column >= 7 && column <= 9);
        }

        internal static string CellText(MarketDataRow row, int column)
        {
            if (row == null)
                throw new ArgumentNullException("row");
            if (row.Host == null)
                throw new ArgumentException("The market data row has no host.", "row");
            if (column < 0 || column >= Columns.Length)
                throw new ArgumentOutOfRangeException("column");

            HostStock host = row.Host;
            switch (column)
            {
                case 0: return host.Region;
                case 1: return host.Name;
                case 2: return host.Gpu;
                case 3: return DecimalText(host.ListedHourlyPerCard, "0.###");
                case 4: return IntegerText(row.IdleCards);
                case 5: return IntegerText(host.TotalCards);
                case 6: return host.CpuModel;
                case 7: return DecimalText(host.CpuPerGpu, "0.##");
                case 8: return ByteText(host.MemoryPerGpuBytes);
                case 9: return ByteText(host.GpuMemoryBytes);
                case 10: return host.RegionSign;
                case 11: return host.Id;
                default: throw new ArgumentOutOfRangeException("column");
            }
        }

        internal static void Save(string path, MarketDataRow[] rows)
        {
            if (String.IsNullOrWhiteSpace(path))
                throw new ArgumentException("A destination path is required.", "path");
            if (rows == null)
                throw new ArgumentNullException("rows");
            if (rows.Any(row => row == null || row.Host == null))
                throw new ArgumentException("Market data contains a row without a host.", "rows");

            string fullPath = Path.GetFullPath(path);
            string directory = Path.GetDirectoryName(fullPath);
            if (String.IsNullOrEmpty(directory) || !Directory.Exists(directory))
                throw new DirectoryNotFoundException("The export folder does not exist.");

            string temporaryPath = Path.Combine(directory, ".autodl-" + Guid.NewGuid().ToString("N") + ".tmp");
            bool completed = false;
            try
            {
                using (var stream = new FileStream(temporaryPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                using (var writer = new StreamWriter(stream, new UTF8Encoding(true)))
                {
                    WriteRecord(writer, Columns);
                    foreach (MarketDataRow row in rows)
                    {
                        string[] cells = new string[Columns.Length];
                        for (int column = 0; column < cells.Length; column++)
                        {
                            string value = CellText(row, column);
                            cells[column] = IsNumericColumn(column) ? value : SafeText(value);
                        }
                        WriteRecord(writer, cells);
                    }
                    writer.Flush();
                    stream.Flush(true);
                }

                if (File.Exists(fullPath))
                    File.Replace(temporaryPath, fullPath, null);
                else
                    File.Move(temporaryPath, fullPath);
                completed = true;
            }
            finally
            {
                if (!completed && File.Exists(temporaryPath))
                    File.Delete(temporaryPath);
            }
        }

        private static void WriteRecord(TextWriter writer, string[] cells)
        {
            for (int index = 0; index < cells.Length; index++)
            {
                if (index > 0)
                    writer.Write(',');
                writer.Write('"');
                writer.Write((cells[index] ?? String.Empty).Replace("\"", "\"\""));
                writer.Write('"');
            }
            writer.Write("\r\n");
        }

        private static string SafeText(string value)
        {
            if (String.IsNullOrEmpty(value))
                return String.Empty;

            int firstText = 0;
            while (firstText < value.Length && (Char.IsWhiteSpace(value[firstText]) || value[firstText] == '\uFEFF'))
                firstText++;
            if ("\t\r\n".IndexOf(value[0]) >= 0 ||
                (firstText < value.Length && "=+-@＝＋－＠".IndexOf(value[firstText]) >= 0))
                return "'" + value;
            return value;
        }

        private static string IntegerText(int? value)
        {
            return value.HasValue ? value.Value.ToString(CultureInfo.InvariantCulture) : String.Empty;
        }

        private static string DecimalText(decimal? value, string format)
        {
            return value.HasValue ? value.Value.ToString(format, CultureInfo.InvariantCulture) : String.Empty;
        }

        private static string ByteText(long? bytes)
        {
            return bytes.HasValue ? ((decimal)bytes.Value / Gibibyte).ToString("0.##", CultureInfo.InvariantCulture) : String.Empty;
        }
    }
}
