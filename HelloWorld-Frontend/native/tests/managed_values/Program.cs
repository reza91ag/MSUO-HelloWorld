using System;
using System.Text.Json;
using System.Text.Json.Nodes;
using MSUO.Client;

var input = new JsonObject { ["Field"] = 1, ["List"] = new JsonArray("A", true) };
var row = new Data("row", "Row", input);
var live = new LiveJSON(new Data("table", "MSUOTable", null, new[] { row }));
var observer = new Counter();
live.Subscribe("row", observer);
input["Field"] = 2;
if (((JsonElement)live.GetValue("row")!).GetProperty("Field").GetInt32() != 1)
    throw new Exception("Mutable caller object leaked into LiveJSON.");
live.SetValue("row", JsonNode.Parse("""{"List":["A",true],"Field":1.0}"""));
if (observer.Count != 0)
    throw new Exception("Equivalent value notified.");
live.SetValue("row", input);
if (observer.Count != 1)
    throw new Exception("Updated value did not notify.");
using (var document = JsonDocument.Parse("""[1,{"Field":"new"}]"""))
    live.SetValue("row", document.RootElement);
if (observer.Count != 2 || row.ValueToJson() != """[1,{"Field":"new"}]""")
    throw new Exception("Structured value did not survive source document disposal.");
Console.WriteLine("PASS managed JsonObject/JsonElement snapshots, get/set, deep equality and change notification.");

sealed class Counter : IObserver
{
    public int Count { get; private set; }
    public void Update(string id) { Count++; }
}
