local ADDON_NAME = ...

LevelStatsDB = LevelStatsDB or {}

local frame = CreateFrame("Frame", "LevelStatsFrame", UIParent)
frame:RegisterEvent("ADDON_LOADED")
frame:RegisterEvent("PLAYER_LOGIN")
frame:RegisterEvent("PLAYER_LOGOUT")
frame:RegisterEvent("PLAYER_XP_UPDATE")
frame:RegisterEvent("CHAT_MSG_COMBAT_XP_GAIN")
frame:RegisterEvent("COMBAT_LOG_EVENT_UNFILTERED")

local state = {
    startedAt = 0,
    xpAtSessionStart = 0,
    xpToLevelStart = 0,
    xpGained = 0,
    kills = 0,
    mobKills = {},
    levelAtStart = 1,
    lastActivityAt = 0,
    graphSamples = {},
    lastGraphSampleAt = 0,
    lastAutoReportAt = 0,
    lastKillAt = 0,
    panel = nil,
    panelText = nil,
    topPanel = nil,
    topPanelText = nil,
}

local GRAPH_INTERVAL_SECONDS = 300
local MAX_GRAPH_SAMPLES = 24
local IDLE_ALERT_MINUTES_DEFAULT = 2
local AUTO_REPORT_MINUTES_DEFAULT = 15

local function now()
    return GetTime()
end

local function clamp(v, minVal, maxVal)
    if v < minVal then
        return minVal
    end
    if v > maxVal then
        return maxVal
    end
    return v
end

local function ensureDB()
    if type(LevelStatsDB) ~= "table" then
        LevelStatsDB = {}
    end
    if type(LevelStatsDB.anchor) ~= "table" then
        LevelStatsDB.anchor = { point = "CENTER", relativePoint = "CENTER", x = 0, y = -220 }
    end
    if type(LevelStatsDB.size) ~= "table" then
        LevelStatsDB.size = { w = 360, h = 240 }
    end
    if type(LevelStatsDB.topAnchor) ~= "table" then
        LevelStatsDB.topAnchor = { point = "CENTER", relativePoint = "CENTER", x = 320, y = -220 }
    end
    if type(LevelStatsDB.topSize) ~= "table" then
        LevelStatsDB.topSize = { w = 320, h = 260 }
    end
    if LevelStatsDB.hidden == nil then
        LevelStatsDB.hidden = false
    end
    if LevelStatsDB.topHidden == nil then
        LevelStatsDB.topHidden = false
    end
    if type(LevelStatsDB.history) ~= "table" then
        LevelStatsDB.history = {}
    end
    if type(LevelStatsDB.autoReportMinutes) ~= "number" then
        LevelStatsDB.autoReportMinutes = AUTO_REPORT_MINUTES_DEFAULT
    end
    if type(LevelStatsDB.idleAlertMinutes) ~= "number" then
        LevelStatsDB.idleAlertMinutes = IDLE_ALERT_MINUTES_DEFAULT
    end
end

local function elapsedSeconds()
    return math.max(1, now() - state.startedAt)
end

local function xpPerHour()
    return math.floor((state.xpGained / elapsedSeconds()) * 3600)
end

local function killsPerHour()
    return math.floor((state.kills / elapsedSeconds()) * 3600)
end

local function avgXpPerKill()
    if state.kills <= 0 then
        return 0
    end
    return math.floor(state.xpGained / state.kills)
end

local function formatDuration(sec)
    local total = math.floor(sec)
    local h = math.floor(total / 3600)
    local m = math.floor((total % 3600) / 60)
    local s = total % 60
    return string.format("%02d:%02d:%02d", h, m, s)
end

local function efficiencyColor(xph)
    if xph >= 30000 then
        return "|cFF00FF00" -- зеленый
    end
    if xph >= 15000 then
        return "|cFFFFFF00" -- желтый
    end
    return "|cFFFF4040" -- красный
end

local function getTopRows(limit)
    local rows = {}
    for mobName, count in pairs(state.mobKills) do
        table.insert(rows, { name = mobName, count = count })
    end
    table.sort(rows, function(a, b)
        if a.count == b.count then
            return a.name < b.name
        end
        return a.count > b.count
    end)
    local maxIdx = math.min(limit or 10, #rows)
    local result = {}
    for i = 1, maxIdx do
        table.insert(result, rows[i])
    end
    return result
end

local function getTopSummary(limit)
    local rows = getTopRows(limit or 3)
    if #rows == 0 then
        return "нет данных"
    end
    local parts = {}
    for _, row in ipairs(rows) do
        table.insert(parts, string.format("%s x%d", row.name, row.count))
    end
    return table.concat(parts, ", ")
end

local function estimateXPTo80()
    local level = UnitLevel("player") or 1
    local currentXP = UnitXP("player") or 0
    local currentXPMax = UnitXPMax("player") or 1

    if level >= 80 then
        return 0
    end

    -- Приближенная оценка: текущий остаток + уровни впереди через растущий множитель.
    local remaining = math.max(0, currentXPMax - currentXP)
    local levelXP = currentXPMax
    for _ = level + 1, 80 do
        levelXP = math.floor(levelXP * 1.12)
        remaining = remaining + levelXP
    end
    return remaining
end

local function formatEta(seconds)
    if not seconds or seconds <= 0 then
        return "--:--:--"
    end
    return formatDuration(seconds)
end

local function etaToNextLevelSeconds()
    local currentXP = UnitXP("player") or 0
    local maxXP = UnitXPMax("player") or 1
    local rem = math.max(0, maxXP - currentXP)
    local xph = xpPerHour()
    if xph <= 0 then
        return nil
    end
    return math.floor((rem / xph) * 3600)
end

local function etaTo80Seconds()
    local rem = estimateXPTo80()
    local xph = xpPerHour()
    if xph <= 0 then
        return nil
    end
    return math.floor((rem / xph) * 3600)
end

local function buildSparkline()
    if #state.graphSamples == 0 then
        -- В начале сессии показываем хотя бы текущую оценку, чтобы не выглядело "сломано".
        local xph = xpPerHour()
        if xph <= 0 then
            return "нет данных"
        end
        return string.rep("=", 6)
    end
    local glyphs = { ".", ":", "-", "=", "+", "*", "#", "%", "@" }
    local minVal = state.graphSamples[1]
    local maxVal = state.graphSamples[1]
    for _, v in ipairs(state.graphSamples) do
        if v < minVal then
            minVal = v
        end
        if v > maxVal then
            maxVal = v
        end
    end

    if maxVal == minVal then
        return string.rep("=", #state.graphSamples)
    end

    local out = {}
    for _, v in ipairs(state.graphSamples) do
        local ratio = (v - minVal) / (maxVal - minVal)
        local idx = clamp(math.floor(ratio * (#glyphs - 1)) + 1, 1, #glyphs)
        table.insert(out, glyphs[idx])
    end
    return table.concat(out, "")
end

local function addHistoryEntry()
    local entry = {
        endedAt = date("%Y-%m-%d %H:%M:%S"),
        duration = math.floor(elapsedSeconds()),
        kills = state.kills,
        xpGained = state.xpGained,
        xph = xpPerHour(),
        kph = killsPerHour(),
        avgXpKill = avgXpPerKill(),
    }
    table.insert(LevelStatsDB.history, 1, entry)
    while #LevelStatsDB.history > 100 do
        table.remove(LevelStatsDB.history)
    end
end

local function resetSession()
    state.startedAt = now()
    state.levelAtStart = UnitLevel("player") or 1
    state.xpAtSessionStart = UnitXP("player") or 0
    state.xpToLevelStart = UnitXPMax("player") or 1
    state.xpGained = 0
    state.kills = 0
    state.mobKills = {}
    state.graphSamples = {}
    state.lastGraphSampleAt = now()
    state.lastAutoReportAt = now()
    state.lastActivityAt = now()
    state.lastKillAt = 0
end

local function savePanelAnchor()
    local point, _, relativePoint, x, y = state.panel:GetPoint(1)
    LevelStatsDB.anchor.point = point
    LevelStatsDB.anchor.relativePoint = relativePoint
    LevelStatsDB.anchor.x = x
    LevelStatsDB.anchor.y = y
    LevelStatsDB.size.w = state.panel:GetWidth()
    LevelStatsDB.size.h = state.panel:GetHeight()
end

local function saveTopPanelAnchor()
    local point, _, relativePoint, x, y = state.topPanel:GetPoint(1)
    LevelStatsDB.topAnchor.point = point
    LevelStatsDB.topAnchor.relativePoint = relativePoint
    LevelStatsDB.topAnchor.x = x
    LevelStatsDB.topAnchor.y = y
    LevelStatsDB.topSize.w = state.topPanel:GetWidth()
    LevelStatsDB.topSize.h = state.topPanel:GetHeight()
end

local function createResizeHint(parent, text)
    local hint = parent:CreateFontString(nil, "OVERLAY", "GameFontNormalSmall")
    hint:SetPoint("BOTTOMRIGHT", parent, "BOTTOMRIGHT", -8, 8)
    hint:SetText(text)
    hint:SetTextColor(0.7, 0.7, 0.7, 1)
end

local function setupDragResize(frameObj, saveFn)
    frameObj:SetMovable(true)
    frameObj:SetResizable(true)
    frameObj:EnableMouse(true)
    frameObj:SetMinResize(240, 160)
    frameObj:RegisterForDrag("LeftButton")

    frameObj:SetScript("OnDragStart", function(self)
        self:StartMoving()
    end)
    frameObj:SetScript("OnDragStop", function(self)
        self:StopMovingOrSizing()
        saveFn()
    end)

    frameObj:SetScript("OnMouseDown", function(self, button)
        if button == "RightButton" then
            self:StartSizing("BOTTOMRIGHT")
        end
    end)
    frameObj:SetScript("OnMouseUp", function(self, button)
        if button == "RightButton" then
            self:StopMovingOrSizing()
            saveFn()
        end
    end)
end

local function createMainPanel()
    local panel = CreateFrame("Frame", "LevelStatsMainPanel", UIParent)
    panel:SetFrameStrata("MEDIUM")
    panel:SetBackdrop({
        bgFile = "Interface\\Tooltips\\UI-Tooltip-Background",
        edgeFile = "Interface\\Tooltips\\UI-Tooltip-Border",
        tile = true,
        tileSize = 16,
        edgeSize = 16,
        insets = { left = 4, right = 4, top = 4, bottom = 4 },
    })
    panel:SetBackdropColor(0, 0, 0, 0.70)
    panel:SetWidth(LevelStatsDB.size.w or 360)
    panel:SetHeight(LevelStatsDB.size.h or 240)

    local a = LevelStatsDB.anchor
    panel:SetPoint(a.point, UIParent, a.relativePoint, a.x, a.y)

    local title = panel:CreateFontString(nil, "OVERLAY", "GameFontNormalLarge")
    title:SetPoint("TOPLEFT", panel, "TOPLEFT", 10, -10)
    title:SetText("|cFF00FF96LevelStats v2|r")

    local text = panel:CreateFontString(nil, "OVERLAY", "GameFontNormal")
    text:SetPoint("TOPLEFT", panel, "TOPLEFT", 10, -34)
    text:SetJustifyH("LEFT")
    text:SetJustifyV("TOP")
    text:SetWidth(panel:GetWidth() - 20)
    text:SetText("Инициализация...")

    createResizeHint(panel, "LMB=move RMB=resize")
    setupDragResize(panel, savePanelAnchor)

    panel:SetScript("OnSizeChanged", function(self)
        text:SetWidth(self:GetWidth() - 20)
    end)

    state.panel = panel
    state.panelText = text

    if LevelStatsDB.hidden then
        panel:Hide()
    else
        panel:Show()
    end
end

local function createTopPanel()
    local panel = CreateFrame("Frame", "LevelStatsTopPanel", UIParent)
    panel:SetFrameStrata("MEDIUM")
    panel:SetBackdrop({
        bgFile = "Interface\\Tooltips\\UI-Tooltip-Background",
        edgeFile = "Interface\\Tooltips\\UI-Tooltip-Border",
        tile = true,
        tileSize = 16,
        edgeSize = 16,
        insets = { left = 4, right = 4, top = 4, bottom = 4 },
    })
    panel:SetBackdropColor(0, 0, 0, 0.70)
    panel:SetWidth(LevelStatsDB.topSize.w or 320)
    panel:SetHeight(LevelStatsDB.topSize.h or 260)

    local a = LevelStatsDB.topAnchor
    panel:SetPoint(a.point, UIParent, a.relativePoint, a.x, a.y)

    local title = panel:CreateFontString(nil, "OVERLAY", "GameFontNormalLarge")
    title:SetPoint("TOPLEFT", panel, "TOPLEFT", 10, -10)
    title:SetText("|cFF00BFFFTop-10 mobs|r")

    local text = panel:CreateFontString(nil, "OVERLAY", "GameFontNormal")
    text:SetPoint("TOPLEFT", panel, "TOPLEFT", 10, -34)
    text:SetJustifyH("LEFT")
    text:SetJustifyV("TOP")
    text:SetWidth(panel:GetWidth() - 20)
    text:SetText("Нет данных")

    createResizeHint(panel, "LMB=move RMB=resize")
    setupDragResize(panel, saveTopPanelAnchor)

    panel:SetScript("OnSizeChanged", function(self)
        text:SetWidth(self:GetWidth() - 20)
    end)

    state.topPanel = panel
    state.topPanelText = text

    if LevelStatsDB.topHidden then
        panel:Hide()
    else
        panel:Show()
    end
end

local function updateTopPanel()
    if not state.topPanelText then
        return
    end
    local rows = getTopRows(10)
    if #rows == 0 then
        state.topPanelText:SetText("Нет убийств в текущей сессии.")
        return
    end
    local lines = {}
    for i, row in ipairs(rows) do
        table.insert(lines, string.format("%02d. %s x%d", i, row.name, row.count))
    end
    state.topPanelText:SetText(table.concat(lines, "\n"))
end

local function currentSummaryText()
    local xph = xpPerHour()
    local xphColor = efficiencyColor(xph)
    local etaLvl = formatEta(etaToNextLevelSeconds())
    local eta80 = formatEta(etaTo80Seconds())

    local lines = {}
    table.insert(lines, string.format("Сессия: %s", formatDuration(elapsedSeconds())))
    table.insert(lines, string.format("Убийства: %d | KPH: %d", state.kills, killsPerHour()))
    table.insert(lines, string.format("XP за сессию: %d", state.xpGained))
    table.insert(lines, string.format("XP/hour: %s%d|r", xphColor, xph))
    table.insert(lines, string.format("Avg XP/kill: %d", avgXpPerKill()))
    table.insert(lines, string.format("ETA до уровня: %s", etaLvl))
    table.insert(lines, string.format("ETA до 80: %s", eta80))
    table.insert(lines, string.format("График 5м XP/h: %s", buildSparkline()))
    table.insert(lines, string.format("Топ: %s", getTopSummary(3)))
    return table.concat(lines, "\n")
end

local function updateMainPanel()
    if not state.panelText then
        return
    end
    state.panelText:SetText(currentSummaryText())
end

local function chat(msg)
    DEFAULT_CHAT_FRAME:AddMessage("|cFF00FF96[LevelStats]|r " .. msg)
end

local function printReportToChat()
    chat(
        string.format(
            "Session %s | Kills=%d | XP=%d | XP/h=%d | KPH=%d | ETA lvl=%s | ETA 80=%s",
            formatDuration(elapsedSeconds()),
            state.kills,
            state.xpGained,
            xpPerHour(),
            killsPerHour(),
            formatEta(etaToNextLevelSeconds()),
            formatEta(etaTo80Seconds())
        )
    )
    chat("Top: " .. getTopSummary(5))
end

local function printLastSessionToChat()
    local last = LevelStatsDB.history[1]
    if not last then
        chat("История пока пуста.")
        return
    end
    chat(
        string.format(
            "Last [%s] %s | Kills=%d | XP=%d | XP/h=%d | KPH=%d",
            last.endedAt,
            formatDuration(last.duration),
            last.kills,
            last.xpGained,
            last.xph,
            last.kph
        )
    )
end

local function printExportToChat()
    local payload = string.format(
        "LS_EXPORT|time=%s|dur=%d|kills=%d|xp=%d|xph=%d|kph=%d|avg=%d|etaLvl=%s|eta80=%s",
        date("%Y-%m-%d %H:%M:%S"),
        math.floor(elapsedSeconds()),
        state.kills,
        state.xpGained,
        xpPerHour(),
        killsPerHour(),
        avgXpPerKill(),
        formatEta(etaToNextLevelSeconds()),
        formatEta(etaTo80Seconds())
    )
    chat(payload)
end

local function addKill(mobName)
    if not mobName or mobName == "" then
        mobName = "Unknown"
    end
    state.kills = state.kills + 1
    state.mobKills[mobName] = (state.mobKills[mobName] or 0) + 1
    state.lastActivityAt = now()
    state.lastKillAt = now()
end

local function parseXPFromCombatMessage(msg)
    if not msg then
        return nil
    end
    -- Локале-независимый разбор: берём первое число из сообщения о получении опыта.
    local firstNumber = string.match(msg, "(%d+)")
    if firstNumber then
        return tonumber(firstNumber)
    end
    return nil
end

local function parseMobNameFromXPMessage(msg)
    if not msg then
        return nil
    end

    -- EN: "Boar dies, you gain 90 experience."
    local en = string.match(msg, "^(.+)%s+[Dd][Ii][Ee][Ss],")
    if en and en ~= "" then
        return en
    end

    -- RU (частые варианты): "Волк умирает, вы получаете ...", "Волк погибает, ..."
    local ru = string.match(msg, "^(.+)%s+умира")
    if ru and ru ~= "" then
        return ru
    end
    ru = string.match(msg, "^(.+)%s+погиба")
    if ru and ru ~= "" then
        return ru
    end

    return nil
end

local function onXPEvent(amount)
    if amount and amount > 0 then
        state.xpGained = state.xpGained + amount
        state.lastActivityAt = now()
        return
    end

    -- Фолбэк: если число из чата не удалось достать, берем разницу через UnitXP.
    local sessionXPNow = (UnitXP("player") or 0) - state.xpAtSessionStart
    if sessionXPNow < 0 then
        sessionXPNow = state.xpGained
    end
    if sessionXPNow > state.xpGained then
        state.xpGained = sessionXPNow
        state.lastActivityAt = now()
    end
end

local function tickPeriodic()
    local t = now()

    if t - state.lastGraphSampleAt >= GRAPH_INTERVAL_SECONDS then
        table.insert(state.graphSamples, xpPerHour())
        if #state.graphSamples > MAX_GRAPH_SAMPLES then
            table.remove(state.graphSamples, 1)
        end
        state.lastGraphSampleAt = t
    end

    local reportIntervalSec = math.max(60, math.floor(LevelStatsDB.autoReportMinutes * 60))
    if t - state.lastAutoReportAt >= reportIntervalSec then
        printReportToChat()
        state.lastAutoReportAt = t
    end

    updateMainPanel()
    updateTopPanel()
end

SLASH_LEVELSTATS1 = "/ls"
SlashCmdList["LEVELSTATS"] = function(msg)
    msg = string.lower(msg or "")
    if msg == "reset" then
        addHistoryEntry()
        resetSession()
        chat("Сессия сброшена.")
    elseif msg == "hide" then
        LevelStatsDB.hidden = true
        if state.panel then
            state.panel:Hide()
        end
    elseif msg == "show" then
        LevelStatsDB.hidden = false
        if state.panel then
            state.panel:Show()
        end
    elseif msg == "top" then
        LevelStatsDB.topHidden = false
        if state.topPanel then
            state.topPanel:Show()
        end
        chat("Окно Top-10 открыто.")
    elseif msg == "top hide" then
        LevelStatsDB.topHidden = true
        if state.topPanel then
            state.topPanel:Hide()
        end
    elseif msg == "report" then
        printReportToChat()
    elseif msg == "session" then
        printLastSessionToChat()
    elseif msg == "export" then
        printExportToChat()
    else
        chat("Команды:")
        chat("/ls show | /ls hide | /ls reset")
        chat("/ls top | /ls top hide")
        chat("/ls report | /ls session | /ls export")
    end
end

frame:SetScript("OnEvent", function(_, event, ...)
    if event == "ADDON_LOADED" then
        local addon = ...
        if addon == "LevelStats" then
            ensureDB()
        end
        return
    end

    if event == "PLAYER_LOGIN" then
        resetSession()
        createMainPanel()
        createTopPanel()
        updateMainPanel()
        updateTopPanel()

        frame:SetScript("OnUpdate", function(_, elapsed)
            state._acc = (state._acc or 0) + elapsed
            if state._acc >= 1 then
                state._acc = 0
                tickPeriodic()
            end
        end)
        return
    end

    if event == "PLAYER_LOGOUT" then
        addHistoryEntry()
        return
    end

    if event == "PLAYER_XP_UPDATE" then
        onXPEvent(nil)
        return
    end

    if event == "CHAT_MSG_COMBAT_XP_GAIN" then
        local msg = ...
        local xp = parseXPFromCombatMessage(msg)
        onXPEvent(xp)
        -- Надёжный фолбэк: когда combat log не даёт kill, считаем kill по XP-сообщению.
        -- Чтобы не дублировать счётчик, учитываем только если прошло немного времени с последнего kill.
        if xp and xp > 0 and (now() - state.lastKillAt) > 1.2 then
            local mobName = parseMobNameFromXPMessage(msg)
            addKill(mobName)
        end
        return
    end

    if event == "COMBAT_LOG_EVENT_UNFILTERED" then
        -- Формат 3.3.5a: timestamp, subEvent, srcGUID, srcName, srcFlags, dstGUID, dstName, dstFlags, ...
        local _, subEvent, srcGUID, _, _, _, dstName = ...
        local playerGuid = UnitGUID("player")
        if subEvent == "PARTY_KILL" and srcGUID == playerGuid then
            addKill(dstName)
        end
    end
end)
