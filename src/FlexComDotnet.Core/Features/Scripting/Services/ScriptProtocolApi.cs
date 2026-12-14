using FlexComDotnet.Core.Features.Protocol.Services;
using FlexComDotnet.Core.Features.Serial.Helpers;

namespace FlexComDotnet.Core.Features.Scripting.Services;

internal sealed class ScriptProtocolApi(IProtocolParserService? protocolParserService)
{
    public string[] GetProtocols()
    {
        if (protocolParserService == null)
            return [];

        return protocolParserService.GetAllDefinitions()
            .Select(d => d.Name)
            .ToArray();
    }

    public Dictionary<string, object>[] GetProtocolFields(string protocolName)
    {
        if (protocolParserService == null || string.IsNullOrEmpty(protocolName))
            return [];

        var parser = protocolParserService.GetParser(protocolName);
        if (parser == null)
            return [];

        var result = new List<Dictionary<string, object>>();

        foreach (var input in parser.GetBuildFieldInputs())
        {
            result.Add(new Dictionary<string, object>
            {
                ["name"] = input.FieldName,
                ["description"] = input.Description,
                ["dataType"] = input.DataType.ToString()
            });
        }

        return result.ToArray();
    }

    public Dictionary<string, object> Parse(string protocolName, string hexFrame)
    {
        var errorResult = new Dictionary<string, object>();

        if (protocolParserService == null)
        {
            errorResult["error"] = "命令格式服务不可用";
            return errorResult;
        }

        if (string.IsNullOrEmpty(protocolName) || string.IsNullOrEmpty(hexFrame))
        {
            errorResult["error"] = "命令格式名称和帧数据均不能为空";
            return errorResult;
        }

        try
        {
            var bytes = HexHelper.HexStringToBytes(hexFrame);
            if (bytes.Length == 0)
            {
                errorResult["error"] = "无效的十六进制数据";
                return errorResult;
            }

            var parsed = protocolParserService.Parse(protocolName, bytes);
            if (!parsed.IsValid)
            {
                errorResult["error"] = parsed.ErrorMessage ?? "解析失败";
                return errorResult;
            }

            var result = new Dictionary<string, object>
            {
                ["isValid"] = true,
                ["checksumValid"] = parsed.ChecksumValid,
                ["protocolName"] = parsed.ProtocolName
            };

            foreach (var field in parsed.Fields)
            {
                result[field.Name] = field.Value ?? field.DisplayValue;
            }

            return result;
        }
        catch (Exception ex)
        {
            errorResult["error"] = ex.Message;
            return errorResult;
        }
    }

    public string Build(string name, Dictionary<string, object> values)
    {
        var parser = protocolParserService?.GetParser(name);
        if (parser == null) return string.Empty;
        return HexHelper.BytesToHexString(parser.BuildFrame(values));
    }
}
