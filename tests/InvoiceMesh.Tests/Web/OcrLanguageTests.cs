using InvoiceMesh.Services.Processing;

namespace InvoiceMesh.Tests.Web;

public class OcrLanguageTests
{
    [Fact]
    public void The_answer_of_tesseract_becomes_a_list_of_languages_by_name()
    {
        var codes = OcrLanguages.Read("List of available languages in \"/usr/share/tesseract-ocr/5/tessdata/\" (4):\nosd\nspa\ndeu\nxyz\n");

        Assert.Equal(["deu", "spa", "xyz"], codes);
        Assert.Equal(["Deutsch", "Spanisch", "xyz"], codes.Select(OcrLanguages.NameOf));
        Assert.Equal(["deu", "eng"], OcrLanguages.Split("deu+eng"));
    }
}
