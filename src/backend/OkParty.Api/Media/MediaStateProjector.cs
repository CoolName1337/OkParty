using System.Text.Json;
using System.Text.Json.Nodes;

namespace OkParty.Api.Media;

/// <summary>Enriches module-owned media references with short-lived URLs for one room member.</summary>
public sealed class MediaStateProjector(MediaService media)
{
    public JsonElement Project(JsonElement state,string roomId,string memberId)
    {
        var root=JsonNode.Parse(state.GetRawText());
        Enrich(root,roomId,memberId);
        return JsonSerializer.SerializeToElement(root);
    }

    private void Enrich(JsonNode? node,string roomId,string memberId)
    {
        if(node is JsonObject obj)
        {
            if(obj.TryGetPropertyValue("mediaAssetId",out var value)
                && value is JsonValue jsonValue && jsonValue.TryGetValue<string>(out var idText)
                && Guid.TryParse(idText,out var assetId))
                obj["mediaUrl"]=media.CreateSessionUrl(assetId,roomId,memberId);
            foreach(var child in obj.ToArray())Enrich(child.Value,roomId,memberId);
        }
        else if(node is JsonArray array)
            foreach(var child in array)Enrich(child,roomId,memberId);
    }
}
