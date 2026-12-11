using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using FlexComDotnet.Core.Features.Checksum.Models;
using FlexComDotnet.Core.Features.Checksum.Services;
using FlexComDotnet.Core.Features.Protocol.Services;
using FlexComDotnet.Core.Features.Scripting.Models;
using FlexComDotnet.Core.Features.Serial.Helpers;
using KeraLua;

namespace FlexComDotnet.Core.Features.Scripting.Services;

/// <summary>Worker entry point. The Lua state receives plain data and a small set of simulated APIs.</summary>
public static class ScriptSimulation
{
    private static readonly byte[] Harness = ReadHarness();

    public static int RunWorker(Stream input, Stream output)
    {
        // The supervising app might exit abruptly while the Lua script is still running.
        using var watchdog = new Timer(_ => Environment.Exit(124), null, TimeSpan.FromSeconds(10), Timeout.InfiniteTimeSpan);
        ScriptSimulationOutput result;
        try
        {
            var request = JsonSerializer.Deserialize<ScriptSimulationInput>(input) ?? throw new InvalidDataException("缺少用例");
            result = Execute(request);
        }
        catch (Exception ex) { result = new(null, [], [], ex.Message); }
        JsonSerializer.Serialize(output, result);
        output.Flush();
        return 0;
    }

    private static byte[] ReadHarness()
    {
        using var stream = typeof(ScriptSimulation).Assembly.GetManifestResourceStream(
            "FlexComDotnet.Core.Features.Scripting.Resources.Simulate.lua")!;
        using var buffer = new MemoryStream();
        stream.CopyTo(buffer);
        return buffer.ToArray();
    }

    internal static ScriptSimulationOutput Execute(ScriptSimulationInput input)
    {
        if (Encoding.UTF8.GetByteCount(input.Source) > 1024 * 1024)
            return new(null, [], [], "模拟脚本超过 1 MiB");
        var checksums = new ChecksumService();
        var parser = new ProtocolParserService(checksums);
        parser.LoadDefinitions(input.Protocols);
        var api = new ScriptProtocolApi(parser);
        LuaAlloc allocator = new LuaMemoryBudget().Allocate;
        var lua = new Lua(allocator, IntPtr.Zero) { Encoding = Encoding.UTF8 };
        LuaFunction host = _ =>
        {
            try { return CallHost(lua, checksums, api); }
            catch (Exception ex)
            {
                // Return plain data to Lua; exceptions must not cross the native callback boundary.
                lua.PushNil();
                lua.PushString(ex.Message);
                return 2;
            }
        };
        try
        {
            lua.OpenLibs();
            lua.Register("host", host);
            if (lua.LoadBuffer(Harness, "@simulation", "t") != LuaStatus.OK)
                throw new InvalidDataException(lua.ToString(-1));
            lua.PushString(input.Source);
            lua.PushString(input.Mode);
            lua.PushString(input.InputHex);
            if (lua.PCall(3, 4, 0) != LuaStatus.OK)
                return new(null, [], [], ReadString(lua, -1) ?? "Lua 模拟失败");
            return new(ReadString(lua, 1), ReadList(lua, 2), ReadList(lua, 3), ReadString(lua, 4));
        }
        finally
        {
            lua.Dispose();
            GC.KeepAlive(host);
            GC.KeepAlive(allocator);
        }
    }

    private static int CallHost(Lua lua, ChecksumService checksums, ScriptProtocolApi api)
    {
        var method = ReadString(lua, 1);
        var arg = ReadString(lua, 2) ?? "";
        switch (method)
        {
            case "hex": lua.PushString(HexHelper.BytesToHexString(HexHelper.HexStringToBytes(arg))); break;
            case "text": lua.PushString(HexHelper.BytesToHexString(lua.ToBuffer(2) ?? [])); break;
            case "crc16":
            case "crc32":
            case "checksum":
                var bytes = HexHelper.HexStringToBytes(arg);
                var algorithm = method switch
                {
                    "crc16" => ChecksumAlgorithmType.Crc16Modbus,
                    "crc32" => ChecksumAlgorithmType.Crc32,
                    _ => ChecksumAlgorithmType.Sum8
                };
                lua.PushString(bytes.Length == 0 ? "" : checksums.CalculateAsHexString(algorithm, bytes));
                break;
            case "protocols": PushValue(lua, JsonSerializer.SerializeToElement(api.GetProtocols())); break;
            case "fields": PushValue(lua, JsonSerializer.SerializeToElement(api.GetProtocolFields(arg))); break;
            case "parse": PushValue(lua, JsonSerializer.SerializeToElement(api.Parse(arg, ReadString(lua, 3) ?? ""))); break;
            case "build":
                var fields = ReadFields(lua, 3);
                try { lua.PushString(api.Build(arg, fields)); }
                catch (Exception) { lua.PushString(""); } // Matches the application bridge's build failure result.
                break;
            default: lua.PushNil(); break;
        }
        return 1;
    }

    private static Dictionary<string, object> ReadFields(Lua lua, int index)
    {
        var fields = new Dictionary<string, object>();
        if (lua.Type(index) != LuaType.Table) return fields;
        var textBytes = 0;
        lua.PushNil();
        while (lua.Next(index))
        {
            if (lua.Type(-2) == LuaType.String) textBytes += lua.RawLen(-2);
            if (lua.Type(-1) == LuaType.String) textBytes += lua.RawLen(-1);
            if (textBytes > 262144 || fields.Count >= 1024) throw new ArgumentException("protocol field limit exceeded");
            if (ReadString(lua, -2) is { } key)
            {
                object? value = lua.Type(-1) switch
                {
                    LuaType.String => ReadString(lua, -1),
                    LuaType.Number when lua.IsInteger(-1) => lua.ToInteger(-1),
                    LuaType.Number => lua.ToNumber(-1),
                    LuaType.Boolean => lua.ToBoolean(-1),
                    _ => null
                };
                if (value != null) fields[key] = value;
            }
            lua.Pop(1);
        }
        return fields;
    }

    private static void PushValue(Lua lua, JsonElement value)
    {
        switch (value.ValueKind)
        {
            case JsonValueKind.Object:
                lua.NewTable();
                foreach (var field in value.EnumerateObject())
                {
                    PushValue(lua, field.Value);
                    lua.SetField(-2, field.Name);
                }
                break;
            case JsonValueKind.Array:
                lua.NewTable();
                var index = 1;
                foreach (var item in value.EnumerateArray())
                {
                    PushValue(lua, item);
                    lua.RawSetInteger(-2, index++);
                }
                break;
            case JsonValueKind.String: lua.PushString(value.GetString()!); break;
            case JsonValueKind.Number when value.TryGetInt64(out var n): lua.PushInteger(n); break;
            case JsonValueKind.Number: lua.PushNumber(value.GetDouble()); break;
            case JsonValueKind.True:
            case JsonValueKind.False: lua.PushBoolean(value.GetBoolean()); break;
            default: lua.PushNil(); break;
        }
    }

    private static string? ReadString(Lua lua, int index) =>
        lua.Type(index) == LuaType.String ? lua.ToString(index, false) : null;

    private static string[] ReadList(Lua lua, int index)
    {
        var items = new string[lua.RawLen(index)];
        for (var i = 0; i < items.Length; i++)
        {
            lua.RawGetInteger(index, i + 1);
            items[i] = ReadString(lua, -1) ?? "";
            lua.Pop(1);
        }
        return items;
    }

    private sealed class LuaMemoryBudget
    {
        private const long Limit = 32 * 1024 * 1024;
        private long _used;

        public unsafe IntPtr Allocate(IntPtr _, IntPtr pointer, nuint oldSize, nuint newSize)
        {
            // Lua supplies a type tag instead of an old allocation size for a fresh block.
            var old = pointer == IntPtr.Zero ? 0L : (long)oldSize;
            var remaining = Limit - (_used - old);
            if (newSize > (nuint)remaining) return IntPtr.Zero;
            if (newSize == 0)
            {
                NativeMemory.Free((void*)pointer);
                _used -= old;
                return IntPtr.Zero;
            }
            try
            {
                var block = (IntPtr)NativeMemory.Realloc((void*)pointer, newSize);
                if (block != IntPtr.Zero) _used += (long)newSize - old;
                return block;
            }
            catch (OutOfMemoryException) { return IntPtr.Zero; }
        }
    }
}
