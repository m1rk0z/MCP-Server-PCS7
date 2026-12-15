using Pcs7Core.Simatic;
using Xunit;

namespace Pcs7Tests;

/// <summary>S7UserTexts.csv of the multilingual text export: reading, grouping by user, import file.</summary>
public class TextExportTests
{
    // Same layout as the file written by IS7Project3.S7LSTExport (CRLF between records, LF inside the location field).
    private const string Csv =
        "\"//Note: You cannot open this export file in the CSV format by double-clicking on the file.\"\r\n" +
        "\"//Use the Excel menu command File > Open to open this file.\"\r\n" +
        "\"$_Languages\"\r\n" +
        "\"9(1) English (United States)\";\"9(1) English (United States)\"\r\n" +
        "\"$_Typ(S7UserTexts)\";\"$_Attrib(MultiLanguage)\"\r\n" +
        "\"//$_Export on 12/15/2026 09:08:24 AM\"\r\n" +
        "\"$$BlockComment$$ PV - Low alarm limit violated\";\"$$BlockComment$$ PV - Low alarm limit violated\";\"P\\Station\\CPU\\S7 Program(1)\\Charts\\Area1\\TIC101\\TIC101\nP\\Station\\CPU\\S7 Program(1)\\Charts\\Area1\\TIC102\\TIC102\nP\\Station\\CPU\\S7 Program(1)\\Blocks\\FB1874\\FB1874\"\r\n" +
        "\"Pump \"\"A\"\" failure\";\"Pump \"\"A\"\" failure\";\"P\\Station\\CPU\\S7 Program(1)\\Charts\\Area1\\TIC102\\TIC102\"\r\n" +
        "\"Area1\";\"Area1\";\"P\\S7jTHOMx-TL\"\r\n";

    [Fact]
    public void Records_keep_quotes_and_multi_line_locations()
    {
        var records = S7TextExport.ReadRecords(Csv);
        Assert.Equal(9, records.Count);
        Assert.Equal("Pump \"A\" failure", records[7][0]);
        Assert.Equal(3, records[6][2].Split('\n').Length);
    }

    [Fact]
    public void Texts_are_grouped_by_instance_type_and_other()
    {
        var s = S7TextExport.Summarize(Csv, null, 200);
        Assert.Equal(3, s["distinctTexts"]);
        Assert.Equal(2, s["instancesWithTexts"]);
        Assert.Equal("9(1) English (United States) -> 9(1) English (United States)", s["languages"]);
        Assert.Single((List<object>)s["blockTypes"]!);
        Assert.Single((List<object>)s["other"]!);
    }

    [Fact]
    public void Filter_matches_block_or_text_and_limit_truncates()
    {
        var byBlock = S7TextExport.Summarize(Csv, "tic102", 200);
        Assert.Equal(1, byBlock["instancesMatched"]);
        var byText = S7TextExport.Summarize(Csv, "low alarm", 1);
        Assert.Equal(2, byText["instancesMatched"]);
        Assert.Single((List<object>)byText["instances"]!);
        Assert.NotNull(byText["truncated"]);
    }

    [Fact]
    public void Users_name_instances_and_block_types()
    {
        var users = S7TextExport.Users(Csv);
        Assert.Equal(new[] { "Area1\\TIC101", "Area1\\TIC102", "type FB1874" }, users["$$BlockComment$$ PV - Low alarm limit violated"]);
        Assert.Equal(new[] { "Area1\\TIC102" }, users["Pump \"A\" failure"]);
    }

    [Fact]
    public void Import_file_has_the_export_header_and_only_the_replacements()
    {
        var csv = S7TextExport.BuildImportCsv(Csv, new[] { "Pump \"A\" failure" }, new[] { "Pump \"A\" fault" });
        var records = S7TextExport.ReadRecords(csv);
        Assert.Equal(7, records.Count);                       // 6 header records + 1 replacement
        Assert.Equal("9(1) English (United States)", records[3][0]);
        Assert.Equal(new[] { "Pump \"A\" failure", "Pump \"A\" fault", "" }, records[6]);
        Assert.Contains("\"Pump \"\"A\"\" fault\"", csv);
    }
}
