-- LevelInZones: рекомендации "куда дальше" на карте, с учётом близости и саблокаций (3.3.5).
local AName = "LevelInZones"

local L = {
	title = "Куда идти дальше",
	level = "Ваш уровень: %d",
	current = "Текущая зона: %s",
	hint = "Рекомендации учитывают уровень + близость зоны. /liz show, /liz hide.",
	shown = "Показ на карте: %s",
	on = "вкл",
	off = "выкл",
	none = "Нет подходящих зон в таблице.",
}

local LEVEL_PLAN = {
	{ min = 1,  max = 5,  zones = {
		{ zone = "Элвиннский лес", sub = {"Североземье", "Рудник Североземья"} },
		{ zone = "Дуротар", sub = {"Долина Испытаний", "Логово Пылающего Клинка"} },
		{ zone = "Остров Лазурной Дымки", sub = {"Долина Аммен", "Оплот Азур"} },
	} },
	{ min = 6,  max = 10, zones = {
		{ zone = "Элвиннский лес", sub = {"Златоземье", "Лесопилка Восточной долины"} },
		{ zone = "Дуротар", sub = {"Деревня Сен'джин", "Холм Громового Хребта"} },
		{ zone = "Остров Лазурной Дымки", sub = {"Оплот Азур", "Серебристое озеро"} },
	} },
	{ min = 11, max = 15, zones = {
		{ zone = "Западный Край", sub = {"Сторожевой холм", "Ферма Сальдена"} },
		{ zone = "Степи", sub = {"Перекресток", "Холм Острого Клыка"} },
		{ zone = "Призрачные земли", sub = {"Транквиллион", "Зиггурат Сангвин"} },
	} },
	{ min = 16, max = 20, zones = {
		{ zone = "Лок Модан", sub = {"Приозерье", "Плотина Сталгорна"} },
		{ zone = "Темные берега", sub = {"Аубердин", "Руины Матистры"} },
		{ zone = "Степи", sub = {"Лагерь Таурахо", "Южные Степи"} },
	} },
	{ min = 21, max = 25, zones = {
		{ zone = "Сумеречный лес", sub = {"Темнолесье", "Воронья Роща"} },
		{ zone = "Ясеневый лес", sub = {"Астранаар", "Застава Зорам"} },
		{ zone = "Предгорья Хилсбрада", sub = {"Южнобережье", "Мельница Таррен"} },
	} },
	{ min = 26, max = 30, zones = {
		{ zone = "Болотина", sub = {"Менетил", "Зеленая Полоса"} },
		{ zone = "Тысяча Игл", sub = {"Ипподром Миражей", "Мерцающая Равнина"} },
		{ zone = "Когтистые горы", sub = {"Солнечная Скала", "Пик Каменного Когтя"} },
	} },
	{ min = 31, max = 35, zones = {
		{ zone = "Тернистая долина", sub = {"Лагерь Эрнестуэя", "Лагерь Гром'гол"} },
		{ zone = "Нагорье Арати", sub = {"Опорный Пункт", "Стромгард"} },
		{ zone = "Пустоши", sub = {"Деревня Ночных Охотников", "Клан Гелкис"} },
	} },
	{ min = 36, max = 40, zones = {
		{ zone = "Пустоши", sub = {"Тень Кладбища", "Круг Камней"} },
		{ zone = "Тернистая долина", sub = {"Несси", "Бухта Торговцев"} },
		{ zone = "Танарис", sub = {"Прибамбасск", "Берег Парового Насоса"} },
	} },
	{ min = 41, max = 45, zones = {
		{ zone = "Танарис", sub = {"Прибамбасск", "Зул'Фаррак (квесты вокруг)"} },
		{ zone = "Фералас", sub = {"Лагерь Мохаче", "Крепость Оперенной Луны"} },
		{ zone = "Кратер Ун'Горо", sub = {"Укрытие Маршала", "Терраса Создателей"} },
	} },
	{ min = 46, max = 50, zones = {
		{ zone = "Кратер Ун'Горо", sub = {"Укрытие Маршала", "Ужасные Заросли"} },
		{ zone = "Фералас", sub = {"Остров Ужаса", "Руины Исилдиена"} },
		{ zone = "Западные Чумные земли", sub = {"Холм Печали", "Андорал"} },
	} },
	{ min = 51, max = 58, zones = {
		{ zone = "Западные Чумные земли", sub = {"Андорал", "Лагерь Промозглого Ветра"} },
		{ zone = "Восточные Чумные земли", sub = {"Часовня Последней Надежды", "Корин Перекресток"} },
		{ zone = "Пылающие степи", sub = {"Перевал Моргана", "Черная гора"} },
	} },
	{ min = 59, max = 63, zones = {
		{ zone = "Полуостров Адского Пламени", sub = {"Траллмар", "Оплот Чести"} },
		{ zone = "Зангартопь", sub = {"Зебра'джин", "Экспедиция Ценариона"} },
		{ zone = "Лес Тероккар", sub = {"Шаттрат", "Каменор"} },
	} },
	{ min = 64, max = 67, zones = {
		{ zone = "Награнд", sub = {"Гарадар", "Кольцо Испытаний"} },
		{ zone = "Острогорье", sub = {"Громовой Молот", "Сильванаар"} },
		{ zone = "Пустоверть", sub = {"Зона 52", "Башня Бурь"} },
	} },
	{ min = 68, max = 72, zones = {
		{ zone = "Борейская тундра", sub = {"Крепость Песни Войны", "Хладарра"} },
		{ zone = "Ревущий фьорд", sub = {"Новый Агаманд", "Валгард"} },
		{ zone = "Драконий Погост", sub = {"Агмаров Молот", "Храм Драконьего Покоя"} },
	} },
	{ min = 73, max = 75, zones = {
		{ zone = "Драконий Погост", sub = {"Крепость Стражей Зимы", "Погибель Галлакронда"} },
		{ zone = "Седые холмы", sub = {"Лагерь Завоевателей", "Серебряный ручей"} },
		{ zone = "Зул'Драк", sub = {"Зим'Торга", "Амфитеатр Страданий"} },
	} },
	{ min = 76, max = 77, zones = {
		{ zone = "Зул'Драк", sub = {"Амфитеатр Страданий", "Гун'Драк"} },
		{ zone = "Низина Шолазар", sub = {"База Нессингвари", "Лагерь Гора Р'ва"} },
		{ zone = "Грозовая гряда", sub = {"К3", "Храм Штормов"} },
	} },
	{ min = 78, max = 80, zones = {
		{ zone = "Грозовая гряда", sub = {"К3", "Ульдуар (квесты вокруг)"} },
		{ zone = "Ледяная Корона", sub = {"Аргент Авангард", "Уступ Смерти"} },
		{ zone = "Низина Шолазар", sub = {"Лагерь Гора Р'ва", "Речной Погост"} },
	} },
}

local EN_TO_RU = {
	["Elwynn Forest"] = "Элвиннский лес",
	["Dun Morogh"] = "Дун Морог",
	["Teldrassil"] = "Телдрассил",
	["Azuremyst Isle"] = "Остров Лазурной Дымки",
	["Durotar"] = "Дуротар",
	["Mulgore"] = "Мулгор",
	["Tirisfal Glades"] = "Трисфальские леса",
	["Eversong Woods"] = "Леса Вечной Песни",
	["Westfall"] = "Западный Край",
	["Loch Modan"] = "Лок Модан",
	["Darkshore"] = "Темные берега",
	["Ghostlands"] = "Призрачные земли",
	["The Barrens"] = "Степи",
	["Redridge Mountains"] = "Красногорье",
	["Duskwood"] = "Сумеречный лес",
	["Silverpine Forest"] = "Серебряный бор",
	["Ashenvale"] = "Ясеневый лес",
	["Stonetalon Mountains"] = "Когтистые горы",
	["Wetlands"] = "Болотина",
	["Hillsbrad Foothills"] = "Предгорья Хилсбрада",
	["Thousand Needles"] = "Тысяча Игл",
	["Desolace"] = "Пустоши",
	["Arathi Highlands"] = "Нагорье Арати",
	["Stranglethorn Vale"] = "Тернистая долина",
	["Tanaris"] = "Танарис",
	["Feralas"] = "Фералас",
	["Un'Goro Crater"] = "Кратер Ун'Горо",
	["Western Plaguelands"] = "Западные Чумные земли",
	["Eastern Plaguelands"] = "Восточные Чумные земли",
	["Burning Steppes"] = "Пылающие степи",
	["Hellfire Peninsula"] = "Полуостров Адского Пламени",
	["Zangarmarsh"] = "Зангартопь",
	["Terokkar Forest"] = "Лес Тероккар",
	["Nagrand"] = "Награнд",
	["Blade's Edge Mountains"] = "Острогорье",
	["Netherstorm"] = "Пустоверть",
	["Borean Tundra"] = "Борейская тундра",
	["Howling Fjord"] = "Ревущий фьорд",
	["Dragonblight"] = "Драконий Погост",
	["Grizzly Hills"] = "Седые холмы",
	["Zul'Drak"] = "Зул'Драк",
	["Sholazar Basin"] = "Низина Шолазар",
	["The Storm Peaks"] = "Грозовая гряда",
	["Icecrown"] = "Ледяная Корона",
}

local SUBZONE_TO_ZONE = {
	["Долина Аммен"] = "Остров Лазурной Дымки",
	["Ammen Vale"] = "Остров Лазурной Дымки",
	["Североземье"] = "Элвиннский лес",
	["Northshire Valley"] = "Элвиннский лес",
	["Долина Испытаний"] = "Дуротар",
	["Valley of Trials"] = "Дуротар",
	["Холодная долина"] = "Дун Морог",
	["Coldridge Valley"] = "Дун Морог",
	["Тенистая долина"] = "Телдрассил",
	["Shadowglen"] = "Телдрассил",
}

local function NormalizeZoneName(name)
	if not name or name == "" then
		return nil
	end
	if EN_TO_RU[name] then
		return EN_TO_RU[name]
	end
	if SUBZONE_TO_ZONE[name] then
		return SUBZONE_TO_ZONE[name]
	end
	for _, block in ipairs(LEVEL_PLAN) do
		for _, z in ipairs(block.zones) do
			if z.zone == name then
				return name
			end
		end
	end
	return nil
end

local function BuildZoneSetForLevel(level)
	local set = {}
	for _, block in ipairs(LEVEL_PLAN) do
		if level >= block.min and level <= block.max then
			for _, z in ipairs(block.zones) do
				set[z.zone] = true
			end
		end
	end
	return set
end

local function PickBlockForLevel(level)
	for _, block in ipairs(LEVEL_PLAN) do
		if level >= block.min and level <= block.max then
			return block
		end
	end
	return LEVEL_PLAN[#LEVEL_PLAN]
end

local function BuildRecommendations(level, currentZoneName)
	local currentBlock = PickBlockForLevel(level)
	local nextBlock = PickBlockForLevel(math.min(80, level + 1))
	local currentSet = BuildZoneSetForLevel(level)
	local rec = {}

	-- 1) Сначала блок текущего уровня
	for _, z in ipairs(currentBlock.zones) do
		local base = 100
		if currentZoneName and z.zone == currentZoneName then
			base = base + 40
		end
		table.insert(rec, { zone = z.zone, sub = z.sub, score = base })
	end

	-- 2) Затем блок следующего уровня (заранее подсказываем, куда бежать)
	for _, z in ipairs(nextBlock.zones) do
		if not currentSet[z.zone] then
			local base = 80
			if currentZoneName and z.zone == currentZoneName then
				base = base + 25
			end
			table.insert(rec, { zone = z.zone, sub = z.sub, score = base })
		end
	end

	table.sort(rec, function(a, b) return a.score > b.score end)
	return rec
end

local function IsCurrentSpotGood(level, currentZoneName, currentSubZoneName)
	if not currentZoneName then
		return false
	end
	local block = PickBlockForLevel(level)
	for _, z in ipairs(block.zones) do
		if z.zone == currentZoneName then
			if not currentSubZoneName or currentSubZoneName == "" then
				return true
			end
			for _, sub in ipairs(z.sub) do
				if sub == currentSubZoneName then
					return true
				end
			end
			return true
		end
	end
	return false
end

local function GetCurrentZoneName()
	local candidates = {
		GetSubZoneText and GetSubZoneText() or "",
		GetRealZoneText and GetRealZoneText() or "",
		GetZoneText and GetZoneText() or "",
	}
	for _, raw in ipairs(candidates) do
		local normalized = NormalizeZoneName(raw)
		if normalized then
			return normalized
		end
	end
	return nil
end

local function GetCurrentSubZoneName()
	local raw = GetSubZoneText and (GetSubZoneText() or "") or ""
	if raw == "" then
		return nil
	end
	return raw
end

local function BuildStatusLine(level, currentZoneName, currentSubZoneName)
	if IsCurrentSpotGood(level, currentZoneName, currentSubZoneName) then
		return "Сейчас можно оставаться здесь и добирать следующий уровень."
	end
	return "Лучше сменить точку фарма/квестов на рекомендованную ниже."
end

local function BuildCurrentText(currentZoneName, currentSubZoneName)
	local zoneTxt = currentZoneName or "неизвестно"
	local subTxt = currentSubZoneName or "неизвестно"
	return string.format(L.current, zoneTxt .. " / " .. subTxt)
end

local function BuildRouteLines(level, currentZoneName)
	local rec = BuildRecommendations(level, currentZoneName)
	local textLines = {}
	local lineCount = 0
	for _, row in ipairs(rec) do
		if lineCount >= 3 then
			break
		end
		local s1 = row.sub and row.sub[1] or "центр"
		local s2 = row.sub and row.sub[2] or "квест-хаб"
		local lvlTo = math.min(80, level + lineCount + 1)
		textLines[#textLines + 1] = (lineCount + 1) .. ") " .. row.zone .. " -> " .. lvlTo .. " | " .. s1 .. ", " .. s2
		lineCount = lineCount + 1
	end
	if #textLines == 0 then
		textLines[1] = L.none
	end
	return textLines
end

local function BuildPanelData(level)
	local currentZoneName = GetCurrentZoneName()
	local currentSubZoneName = GetCurrentSubZoneName()
	local statusLine = BuildStatusLine(level, currentZoneName, currentSubZoneName)
	local currentLine = BuildCurrentText(currentZoneName, currentSubZoneName)
	local routeLines = BuildRouteLines(level, currentZoneName)
	return statusLine, currentLine, routeLines
end

-- keep old helper names removed
local mapLabel = CreateFrame("Frame", "LevelInZonesMapLabel", WorldMapFrame)
mapLabel:SetWidth(340)
mapLabel:SetHeight(130)
mapLabel:SetPoint("BOTTOM", WorldMapFrame, "BOTTOM", 0, 18)

mapLabel.bg = mapLabel:CreateTexture(nil, "BACKGROUND")
mapLabel.bg:SetTexture("Interface\\Tooltips\\UI-Tooltip-Background")
mapLabel.bg:SetAllPoints(mapLabel)
mapLabel.bg:SetVertexColor(0, 0, 0, 0.52)

mapLabel.title = mapLabel:CreateFontString(nil, "OVERLAY", "GameFontNormal")
mapLabel.title:SetPoint("TOPLEFT", mapLabel, "TOPLEFT", 8, -6)
mapLabel.title:SetTextColor(1.0, 0.85, 0.25)
mapLabel.title:SetText(L.title)

mapLabel.levelLine = mapLabel:CreateFontString(nil, "OVERLAY", "GameFontHighlightSmall")
mapLabel.levelLine:SetPoint("TOPLEFT", mapLabel.title, "BOTTOMLEFT", 0, -4)
mapLabel.levelLine:SetTextColor(0.75, 0.95, 1.0)

mapLabel.routes = mapLabel:CreateFontString(nil, "OVERLAY", "GameFontHighlightSmall")
mapLabel.routes:SetPoint("TOPLEFT", mapLabel.levelLine, "BOTTOMLEFT", 0, -5)
mapLabel.routes:SetWidth(324)
mapLabel.routes:SetJustifyH("LEFT")
mapLabel.routes:SetJustifyV("TOP")
mapLabel.routes:SetTextColor(0.35, 1.0, 0.35)

mapLabel.current = mapLabel:CreateFontString(nil, "OVERLAY", "GameFontHighlightSmall")
mapLabel.current:SetPoint("TOPLEFT", mapLabel.routes, "BOTTOMLEFT", 0, -4)
mapLabel.current:SetWidth(324)
mapLabel.current:SetJustifyH("LEFT")
mapLabel.current:SetTextColor(0.9, 0.9, 0.9)

local function UpdateMapLabel()
	LevelInZonesDB = LevelInZonesDB or {}
	if LevelInZonesDB.hidden then
		mapLabel:Hide()
		return
	end

	local playerLevel = UnitLevel("player") or 1
	local statusLine, currentLine, textLines = BuildPanelData(playerLevel)

	mapLabel.levelLine:SetText(string.format(L.level, playerLevel))
	mapLabel.routes:SetText(statusLine .. "\n" .. table.concat(textLines, "\n"))
	mapLabel.current:SetText(currentLine)

	if WorldMapFrame and WorldMapFrame:IsShown() then
		mapLabel:Show()
	else
		mapLabel:Hide()
	end
end

mapLabel:SetScript("OnShow", UpdateMapLabel)
WorldMapFrame:HookScript("OnShow", UpdateMapLabel)
WorldMapFrame:HookScript("OnHide", function() mapLabel:Hide() end)

local ev = CreateFrame("Frame")
ev:RegisterEvent("PLAYER_ENTERING_WORLD")
ev:RegisterEvent("ZONE_CHANGED")
ev:RegisterEvent("ZONE_CHANGED_NEW_AREA")
ev:SetScript("OnEvent", UpdateMapLabel)

SLASH_LEVELINZONES1 = "/liz"
SLASH_LEVELINZONES2 = "/levelinzones"
SlashCmdList["LEVELINZONES"] = function(msg)
	msg = (msg or ""):lower()
	LevelInZonesDB = LevelInZonesDB or {}

	if msg == "hide" then
		LevelInZonesDB.hidden = true
		UpdateMapLabel()
		DEFAULT_CHAT_FRAME:AddMessage("|cff00ff00" .. AName .. "|r: " .. string.format(L.shown, L.off))
		return
	end

	if msg == "show" then
		LevelInZonesDB.hidden = false
		UpdateMapLabel()
		DEFAULT_CHAT_FRAME:AddMessage("|cff00ff00" .. AName .. "|r: " .. string.format(L.shown, L.on))
		return
	end

	UpdateMapLabel()
	DEFAULT_CHAT_FRAME:AddMessage(L.hint, 0.6, 0.6, 0.6)
end

local boot = CreateFrame("Frame")
boot:RegisterEvent("ADDON_LOADED")
boot:SetScript("OnEvent", function(_, _, name)
	if name ~= AName then return end
	UpdateMapLabel()
	boot:UnregisterEvent("ADDON_LOADED")
end)

_G.LevelInZones_Update = UpdateMapLabel
