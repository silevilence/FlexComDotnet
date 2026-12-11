-- Only the environment below is visible to the saved script.
local source, mode, input = ...
local sent, logs, total, clock = {}, {}, 0, 0
local invoke = host
local function host(method, arg, extra)
    assert(type(arg) ~= "string" or #arg <= 262144, "simulation frame size limit exceeded")
    assert(type(extra) ~= "string" or #extra <= 262144, "simulation frame size limit exceeded")
    local value, err = invoke(method, arg, extra)
    if err then error(err, 2) end
    return value
end
local function record(list, value)
    total = total + #value
    assert(#list < 1024 and total <= 1024 * 1024, "simulation output limit exceeded")
    list[#list + 1] = value
end
local function log(level, message) record(logs, level .. ": " .. tostring(message)) end
local function copy(lib)
    local t = {}
    for k, v in pairs(lib) do t[k] = v end
    return t
end
local function bytesToHex(t)
    local bytes = {}
    local base = t[0] ~= nil and 0 or 1
    for i = 1, t.Length or #t do
        local b = math.tointeger(t[i - 1 + base])
        assert(b and b >= 0 and b <= 255, "expected bytes in range 0..255")
        bytes[i] = string.format("%02X", b)
    end
    return table.concat(bytes, " ")
end
local api = {
    log = function(s) log("Info", s) end,
    logDebug = function(s) log("Debug", s) end,
    logWarning = function(s) log("Warning", s) end,
    logError = function(s) log("Error", s) end,
    getTimestamp = function() return clock end,
    crc16 = function(s) return host("crc16", s) end,
    crc32 = function(s) return host("crc32", s) end,
    checksum = function(s) return host("checksum", s) end,
    bytesToHex = bytesToHex,
    hexToBytes = function(s)
        local bytes = { Length = 0 }
        for pair in host("hex", s):gmatch("%x%x") do
            bytes[bytes.Length] = tonumber(pair, 16)
            bytes.Length = bytes.Length + 1
        end
        return bytes
    end
}
if mode == "script" then
    api.send = function(s)
        local frame = host("hex", s)
        if frame == "" then return false end
        record(sent, frame)
        return true
    end
    api.sendText = function(s)
        record(sent, host("text", s))
        return true
    end
    api.sendBytes = function(bytes)
        record(sent, bytesToHex(bytes))
        return true
    end
    api.delay = function(ms) clock = clock + math.max(0, math.tointeger(ms)) end
    api.getProtocols = function() return host("protocols") end
    api.getProtocolFields = function(name) return host("fields", name) end
    api.parse = function(name, frame) return host("parse", name, frame) end
    api.build = function(name, fields) return host("build", name, fields) end
end
local env = {
    assert = assert, error = error, ipairs = ipairs, pairs = pairs, next = next, select = select,
    pcall = pcall, xpcall = xpcall, type = type, tostring = tostring, tonumber = tonumber,
    rawequal = rawequal, rawget = rawget, rawlen = rawlen, rawset = rawset, setmetatable = setmetatable,
    math = copy(math), string = copy(string), table = copy(table), utf8 = copy(utf8),
    _VERSION = _VERSION, FCom = api, inputHex = input, print = api.log
}
env._G = env
local function run()
    local chunk, err = load(source, "@script.lua", "t", env)
    if not chunk then error(err, 0) end
    chunk()
    if mode == "script" then return nil end
    local name = mode == "tx" and "onSend" or "onReceive"
    local callback = env[name]
    assert(type(callback) == "function", "missing Hook function: " .. name)
    local value = callback(input)
    local frame
    if value == nil or value == "" then
        frame = mode == "reply" and "" or input
    else
        frame = host("hex", tostring(value))
        assert(frame ~= "", "Hook returned invalid hex bytes")
    end
    if mode == "tx" or (mode == "reply" and frame ~= "") then record(sent, frame) end
    return frame
end
local ok, output = xpcall(run, function(e) return debug.traceback(tostring(e), 2):sub(1, 4096) end)
if ok then return output, sent, logs, nil end
return nil, sent, logs, output
