using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using InvoiceMesh.Core.Validation;
using InvoiceMesh.Data.Entities;

namespace InvoiceMesh.Api;

/// <summary>
/// The description of the API as an OpenAPI document (/api/v1/openapi.json), written by hand: it is small, and it needs no further package. A test compares its
/// addresses with those the application really has.
/// </summary>
public static class ApiDescription
{
    private static readonly JsonSerializerOptions Indented = new() { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    public static string Json(string server)
    {
        var document = new JsonObject
        {
            ["openapi"] = "3.0.3",
            ["info"] = new JsonObject
            {
                ["title"] = "InvoiceMesh",
                ["version"] = "1",
                ["description"] = "Rechnungen einliefern, ihren Stand abfragen und ihre Daten abholen. Jeder Fehler ist JSON mit „code“ für das Programm und „message“ für den Menschen; bei 500 dieselbe Anfrage später wiederholen.",
            },
            ["servers"] = new JsonArray(new JsonObject { ["url"] = server.TrimEnd('/') }),
            ["security"] = new JsonArray(new JsonObject { ["bearer"] = new JsonArray() }, new JsonObject { ["apiKey"] = new JsonArray() }),
            ["paths"] = new JsonObject
            {
                ["/api/v1/invoices"] = new JsonObject
                {
                    ["post"] = Import(),
                    ["get"] = Operation("Belege auflisten, der neueste zuerst", Ok("Die Belege", new JsonObject
                    {
                        ["type"] = "object",
                        ["properties"] = new JsonObject { ["documents"] = new JsonObject { ["type"] = "array", ["items"] = Ref("Document") } },
                    }), [400],
                    [
                        Query("since", "Nur Belege, die seit diesem Zeitpunkt eingegangen sind", new JsonObject { ["type"] = "string", ["format"] = "date-time" }),
                        Query("status", "Nur Belege in diesem Stand", Values<ProcessingStatus>()),
                        Query("limit", "Höchstens so viele", new JsonObject { ["type"] = "integer", ["minimum"] = 1, ["maximum"] = 500, ["default"] = 100 }),
                    ]),
                },
                ["/api/v1/invoices/{id}"] = One("Stand eines Belegs, seine Dateien und Adressen", Ok("Der Beleg", new JsonObject
                {
                    ["type"] = "object",
                    ["properties"] = new JsonObject
                    {
                        ["summary"] = Ref("Document"),
                        ["processingError"] = new JsonObject { ["type"] = "string", ["description"] = "Warum er nicht verarbeitet werden konnte" },
                        ["files"] = new JsonObject
                        {
                            ["type"] = "array",
                            ["items"] = new JsonObject
                            {
                                ["type"] = "object",
                                ["properties"] = new JsonObject
                                {
                                    ["id"] = Type("integer"), ["kind"] = Values<GeneratedKind>(), ["fileName"] = Type("string"),
                                    ["current"] = new JsonObject { ["type"] = "boolean", ["description"] = "false: aus einem früheren Stand der Daten" }, ["url"] = Type("string"),
                                },
                            },
                        },
                        ["links"] = new JsonObject { ["type"] = "object", ["additionalProperties"] = Type("string") },
                    },
                })),
                ["/api/v1/invoices/{id}/normalized"] = One("Die Daten in deinen eigenen Feldern", Ok("Die Daten", Type("object")), 409),
                ["/api/v1/invoices/{id}/extracted"] = One("Die gelesenen Daten mit Fundstelle und Lesesicherheit", Ok("Die gelesenen Daten", Type("object")), 409),
                ["/api/v1/invoices/{id}/report"] = One("Der Prüfbericht", Ok("Der Prüfbericht", Type("object")), 409),
                ["/api/v1/invoices/{id}/original"] = One("Die Originaldatei", File("Die Datei, wie sie eingeliefert wurde")),
                ["/api/v1/invoices/{id}/embedded"] = One("Das XML aus einem PDF mit eingebetteter Rechnung", File("Das XML, wie es im PDF steckte"), 409),
                ["/api/v1/invoices/{id}/xrechnung"] = One("Die XRechnung aus den aktuellen Daten", File("Die XRechnung", "application/xml"), 409),
                ["/api/v1/invoices/{id}/files/{fileId}"] = One("Eine erzeugte Datei", File("Die Datei")),
            },
            ["components"] = new JsonObject
            {
                ["securitySchemes"] = new JsonObject
                {
                    ["bearer"] = new JsonObject { ["type"] = "http", ["scheme"] = "bearer" },
                    ["apiKey"] = new JsonObject { ["type"] = "apiKey", ["in"] = "header", ["name"] = "X-Api-Key" },
                },
                ["schemas"] = new JsonObject { ["Document"] = Document(), ["Error"] = Error(), ["ImportResult"] = ImportResult() },
            },
        };
        ((JsonArray)document["paths"]!["/api/v1/invoices/{id}/files/{fileId}"]!["get"]!["parameters"]!).Add(PathId("fileId"));
        return document.ToJsonString(Indented);
    }

    private static JsonObject Import()
    {
        var operation = Operation("Eine oder mehrere Dateien einliefern (PDF, XML, Bild oder ZIP)", new JsonObject
        {
            ["202"] = Content("Angenommen, die Verarbeitung läuft", Ref("ImportResult")),
            ["422"] = Content("Keine der Dateien ließ sich aufnehmen", Ref("ImportResult")),
            ["503"] = Content("InvoiceMesh kann gerade nichts speichern: „documents“ ist aufgenommen, „notTaken“ später noch einmal senden", Ref("ImportResult")),
        }, [400, 413]);
        operation["parameters"] = new JsonArray(new JsonObject
        {
            ["name"] = "X-File-Name", ["in"] = "header", ["description"] = "Der Dateiname, wenn die Datei selbst der Inhalt der Anfrage ist (Umlaute prozentkodiert)", ["schema"] = Type("string"),
        });
        operation["requestBody"] = new JsonObject
        {
            ["required"] = true,
            ["content"] = new JsonObject
            {
                ["multipart/form-data"] = new JsonObject
                {
                    ["schema"] = new JsonObject
                    {
                        ["type"] = "object",
                        ["properties"] = new JsonObject { ["file"] = new JsonObject { ["type"] = "array", ["items"] = new JsonObject { ["type"] = "string", ["format"] = "binary" } } },
                    },
                },
                ["application/octet-stream"] = new JsonObject { ["schema"] = new JsonObject { ["type"] = "string", ["format"] = "binary" } },
            },
        };
        return operation;
    }

    private static JsonObject One(string summary, JsonObject responses, params int[] errors)
        => new() { ["get"] = Operation(summary, responses, [404, .. errors], [PathId("id")]) };

    private static JsonObject Operation(string summary, JsonObject responses, int[] errors, JsonObject[]? parameters = null)
    {
        foreach (var status in errors.Concat([401, 403, 500]).Order())
        {
            responses[status.ToString(System.Globalization.CultureInfo.InvariantCulture)] = Content(status switch
            {
                400 => "Die Anfrage stimmt nicht",
                401 => "Kein gültiger Schlüssel",
                403 => "Der Schlüssel darf das nicht",
                404 => "Das gibt es nicht",
                409 => "Noch nicht vorhanden oder nicht möglich",
                413 => "Zu groß",
                _ => "Fehler der Anwendung: später wiederholen",
            }, Ref("Error"));
        }

        var operation = new JsonObject { ["summary"] = summary, ["responses"] = responses };
        if (parameters is { Length: > 0 })
        {
            operation["parameters"] = new JsonArray([.. parameters]);
        }

        return operation;
    }

    private static JsonObject Document() => new()
    {
        ["type"] = "object",
        ["properties"] = new JsonObject
        {
            ["id"] = Type("integer"),
            ["fileName"] = Type("string"),
            ["source"] = Values<InvoiceSource>(),
            ["sourceDetail"] = Type("string"),
            ["receivedDate"] = Format("date-time"),
            ["processingStatus"] = Values<ProcessingStatus>(),
            ["processedDate"] = Format("date-time"),
            ["validationStatus"] = Values<ValidationStatus>(),
            ["errors"] = Type("integer"),
            ["warnings"] = Type("integer"),
            ["needsReview"] = new JsonObject { ["type"] = "boolean", ["description"] = "Ein Mensch soll den Beleg ansehen" },
            ["duplicateOf"] = new JsonObject { ["type"] = "integer", ["description"] = "Dieselbe Datei gab es schon als diesen Beleg" },
            ["xrechnungReady"] = Type("boolean"),
            ["format"] = Type("string"),
            ["invoiceNumber"] = Type("string"),
            ["invoiceDate"] = Format("date"),
            ["dueDate"] = Format("date"),
            ["seller"] = Type("string"),
            ["buyer"] = Type("string"),
            ["currency"] = Type("string"),
            ["grossTotal"] = Type("number"),
            ["sha256"] = Type("string"),
        },
    };

    private static JsonObject Error() => new()
    {
        ["type"] = "object",
        ["required"] = new JsonArray("code", "message"),
        ["properties"] = new JsonObject
        {
            ["code"] = new JsonObject
            {
                ["type"] = "string",
                ["enum"] = new JsonArray([.. typeof(ApiError).GetFields().Select(f => (JsonNode)(string)f.GetRawConstantValue()!)]),
            },
            ["message"] = Type("string"),
        },
    };

    private static JsonObject ImportResult() => new()
    {
        ["type"] = "object",
        ["properties"] = new JsonObject
        {
            ["code"] = new JsonObject { ["type"] = "string", ["description"] = "Bei 422: nothing_taken, bei 503: storage_unavailable" },
            ["message"] = new JsonObject { ["type"] = "string", ["description"] = "Bei 422 und 503: was los ist" },
            ["documents"] = new JsonObject
            {
                ["type"] = "array",
                ["items"] = new JsonObject
                {
                    ["type"] = "object",
                    ["properties"] = new JsonObject
                    {
                        ["id"] = Type("integer"), ["fileName"] = Type("string"), ["processingStatus"] = Values<ProcessingStatus>(),
                        ["duplicateOf"] = new JsonObject { ["type"] = "integer", ["description"] = "Dieselbe Datei gab es schon als diesen Beleg" }, ["url"] = Type("string"),
                    },
                },
            },
            ["problems"] = new JsonObject { ["type"] = "array", ["items"] = Type("string"), ["description"] = "Je Datei, die nicht aufgenommen wurde, ein Satz" },
            ["notTaken"] = new JsonObject { ["type"] = "array", ["items"] = Type("string"), ["description"] = "Nur bei 503: die Dateien, die wegen der Störung fehlen („belege.zip: a.pdf“ in einem ZIP)" },
        },
    };

    private static JsonObject Type(string type) => new() { ["type"] = type };

    private static JsonObject Format(string format) => new() { ["type"] = "string", ["format"] = format };

    private static JsonObject Ref(string schema) => new() { ["$ref"] = "#/components/schemas/" + schema };

    private static JsonObject Values<T>() where T : struct, Enum
        => new() { ["type"] = "string", ["enum"] = new JsonArray([.. Enum.GetNames<T>().Select(n => (JsonNode)JsonNamingPolicy.CamelCase.ConvertName(n))]) };

    private static JsonObject Query(string name, string description, JsonObject schema) => new() { ["name"] = name, ["in"] = "query", ["description"] = description, ["schema"] = schema };

    private static JsonObject PathId(string name) => new() { ["name"] = name, ["in"] = "path", ["required"] = true, ["schema"] = Type("integer") };

    private static JsonObject Content(string description, JsonObject schema)
        => new() { ["description"] = description, ["content"] = new JsonObject { ["application/json"] = new JsonObject { ["schema"] = schema } } };

    private static JsonObject Ok(string description, JsonObject schema) => new() { ["200"] = Content(description, schema) };

    private static JsonObject File(string description, string type = "application/octet-stream")
        => new() { ["200"] = new JsonObject { ["description"] = description, ["content"] = new JsonObject { [type] = new JsonObject { ["schema"] = Format("binary") } } } };
}
