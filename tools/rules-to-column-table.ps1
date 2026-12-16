param(
    [string]$Rules = 'F:\Code\ShapezEditor\ShapeEditor\out\rules-full\strip-rules.jsonl',
    [string]$Template = 'F:\Code\ShapezEditor\ShapeEditor\tables\conditions-columns-folded.json',
    [string]$Out = 'F:\Code\ShapezEditor\ShapeEditor\out\conditions-learned.json',
    [string]$Name = 'G5-learned-v1',
    [switch]$FoldFlagSwap,
    [switch]$NoCrossTypeMerge
)

# 拆 hybrid 学习规则（strip-rules.jsonl，每组有序规则列表，一行一条规则）→ 列条件表 JSON
#  - 每条规则 = 组自身类型条件 + 若干原子（feature = value）的交集
#  - 逐列：q1/q3（不折叠，单列行）进 q13 表；q2 进 q2 表
#  - 隐含筛选：本列 enable=1 ⇒ key.enable.self = '1'
#  - 同层其他象限 enable 原子 → key.enable[role] = '1' / '0'
#  - 全部 continue=true（规则独立取并集；规则自带类型条件）

$ErrorActionPreference = 'Stop'
chcp 65001 > $null
[Console]::OutputEncoding = [System.Text.UTF8Encoding]::new()

$template = Get-Content -Path $Template -Raw -Encoding UTF8 | ConvertFrom-Json
$ruleLines = Get-Content -Path $Rules -Encoding UTF8 | Where-Object { $_.Trim() }

$typeNames = @('empty', 'pin', 'shape', 'crystal')

$q13Rules = New-Object System.Collections.ArrayList
$q2Rules = New-Object System.Collections.ArrayList
$order = 100
$skipped = 0

function Make-Key {
    return [ordered]@{
        types = [ordered]@{ self = '*****'; nearQ0 = '*****'; farQ0 = '*****'; opposite = '*****' }
        enable = [ordered]@{ self = '1'; nearQ0 = '*'; farQ0 = '*'; opposite = '*' }
    }
}

function Atom-Type($role, $layer, $value) {
    return [ordered]@{ at = [ordered]@{ layer = "L$layer"; role = $role }; value = $value; from = 'inline' }
}

function Atom-Support($role, $layer, $flag, $value) {
    return [ordered]@{ at = [ordered]@{ layer = "L$layer"; role = $role }; flag = $flag; value = $value; from = 'inline' }
}

function Switch-Flag([string]$f) {
    switch ($f) {
        'left' { 'right' }
        'right' { 'left' }
        'diagLeft' { 'diagRight' }
        'diagRight' { 'diagLeft' }
        default { $f }
    }
}

$errorRows = @()

# 先解析所有规则，把「同列、同层、同条件、不同类型」的规则合并成一条（self 类型写成 any 取值集合）。
$parsedRules = @()
foreach ($line in $ruleLines) { $parsedRules += ($line | ConvertFrom-Json) }

$mergedGroups = [ordered]@{}
foreach ($r0 in $parsedRules) {
    $canon = New-Object System.Collections.ArrayList
    foreach ($a in @($r0.atoms)) {
        $kind0 = [string]$a.kind
        if ($kind0 -eq 'type') {
            if ($a.PSObject.Properties.Name -contains 'values') { $vs = (@($a.values | Sort-Object) -join ',') } else { $vs = [string]$a.value }
            [void]$canon.Add(("t|" + [string]$a.role + "|" + [int]$a.layer + "|" + $vs))
        }
        elseif ($kind0 -eq 'support') {
            [void]$canon.Add(("s|" + [string]$a.role + "|" + [int]$a.layer + "|" + [string]$a.flag + "|" + [string]$a.value))
        }
        elseif ($kind0 -eq 'enable') {
            [void]$canon.Add(("e|" + [string]$a.role + "|" + [string]$a.value))
        }
        else {
            [void]$canon.Add(("?|" + $kind0))
        }
    }

    $canonKey = (@($canon.ToArray() | Sort-Object) -join ';')
    $gkey = ("{0}|{1}|{2}" -f [int]$r0.column, [int]$r0.layer, $canonKey)
    if ($NoCrossTypeMerge) {
        $gkey = $gkey + ("|{0}|{1}" -f [int]$r0.type, [int]$r0.rule)
    }
    if (-not $mergedGroups.Contains($gkey)) { $mergedGroups[$gkey] = New-Object System.Collections.ArrayList }
    [void]$mergedGroups[$gkey].Add($r0)
}

$mergedSeq = 0

foreach ($gkey in @($mergedGroups.Keys)) {
    $members = @($mergedGroups[$gkey])
    $r = $members[0]
    $col = [int]$r.column
    $layer = [int]$r.layer
    $ruleNo = [int]$r.rule
    $typeList = @($members | ForEach-Object { [int]$_.type } | Sort-Object -Unique)
    $isPooled = ($typeList.Count -eq 1 -and $typeList[0] -lt 0)
    $typeText = $(if ($isPooled) { 'pool' } else { $typeList -join '-' })

    $conditions = New-Object System.Collections.ArrayList
    $enableSet = @{}
    $bad = $false

    # 组自身类型约束（单类型 = 原样；跨类型合并 = any 取值集合；池化 = 类型条件已在 atoms 里）
    if ($isPooled) {
        # 池化规则：self 类型约束由学习出的 atoms 提供，这里不再自动补。
    }
    elseif ($typeList.Count -le 1) {
        [void]$conditions.Add((Atom-Type 'self' $layer $typeNames[$typeList[0]]))
    }
    else {
        $anySelf = New-Object System.Collections.ArrayList
        foreach ($t0 in $typeList) { [void]$anySelf.Add((Atom-Type 'self' $layer $typeNames[$t0])) }
        [void]$conditions.Add([ordered]@{ any = @($anySelf.ToArray()) })
    }

    foreach ($a in @($r.atoms)) {
        $kind = [string]$a.kind

        if ($kind -eq 'type') {
            $role = [string]$a.role
            $flayer = [int]$a.layer
            if ($a.PSObject.Properties.Name -contains 'values') {
                $vals = @($a.values)
                if ($vals.Count -le 1) {
                    [void]$conditions.Add((Atom-Type $role $flayer ([string]$vals[0])))
                }
                else {
                    $any = New-Object System.Collections.ArrayList
                    foreach ($vn in $vals) { [void]$any.Add((Atom-Type $role $flayer ([string]$vn))) }
                    [void]$conditions.Add([ordered]@{ any = @($any.ToArray()) })
                }
            }
            else {
                [void]$conditions.Add((Atom-Type $role $flayer ([string]$a.value)))
            }
        }
        elseif ($kind -eq 'support') {
            $role = [string]$a.role
            $flayer = [int]$a.layer
            [void]$conditions.Add((Atom-Support $role $flayer ([string]$a.flag) ([bool]$a.value)))
        }
        elseif ($kind -eq 'enable') {
            $role = [string]$a.role
            $value = [bool]$a.value
            $enableSet[$role] = $(if ($value) { '1' } else { '0' })
        }
        else {
            $bad = $true
        }
    }

    if ($bad) {
        $skipped++
        $errorRows += ("{0}#{1}`t未知原子类型" -f $r.group, $ruleNo)
        continue
    }

    $order++
    $stripPos = 4 - $layer
    $strip = ''
    for ($i = 0; $i -lt 5; $i++) { $strip += $(if ($i -eq $stripPos) { '1' } else { '.' }) }

    $key = Make-Key
    foreach ($role in $enableSet.Keys) { $key.enable[$role] = $enableSet[$role] }

    $cols = @("q{0}" -f $col)
    $mirrorValue = $null

    $mergedSeq++
    $idSuffix = $(if ($typeList.Count -gt 1) { "m" + $mergedSeq } else { "learned" })

    $rule = [ordered]@{
        id      = ("q{0}.L{1}.t{2}.r{3}.{4}" -f $col, $layer, $typeText, $ruleNo, $idSuffix)
        source  = ("L{0}#learned-t{1}#r{2}/q{3}" -f $layer, $typeText, $ruleNo, $col)
        ruleId  = ("L{0}#learned-t{1}#r{2}" -f $layer, $typeText, $ruleNo)
        branch  = [ordered]@{ index = 1; count = 1 }
        column  = ("q{0}" -f $col)
        columns = $cols
        mirror  = $mirrorValue
        layer   = "L$layer"
        order   = $order
        continue = $true
        key     = $key
        conditions = @($conditions)
        strip   = $strip
        group   = ("learned-t{0}#r{1}" -f $typeText, $ruleNo)
        note    = ("拆 hybrid 学习规则（优先级链第 {0} 条）：q{1} L{2} 类型{3}" -f $ruleNo, $col, $layer, $typeText)
    }

    if ($col -eq 2) {
        [void]$q2Rules.Add($rule)
    }
    else {
        [void]$q13Rules.Add($rule)
    }
}

$doc = [ordered]@{
    schema = 'g5-column-table/1'
    name = $Name
    source = 'tables/conditions-r184.json'
    note = '拆 hybrid 学习规则表（--g5 minrule 有序规则列表，逐列不折叠）：类型 20 + 支撑 64 + 同层其他象限 enable 3，本列 enable=1 为筛选'
    roles = $template.roles
    typeWindowOrder = $template.typeWindowOrder
    semantics = $template.semantics
    'prefix-semantics' = $template.'prefix-semantics'
    driver = $template.driver
    tables = [ordered]@{
        q2 = [ordered]@{ columns = @('q2'); rules = @($q2Rules.ToArray()) }
        q13 = [ordered]@{ columns = @('q1', 'q3'); rules = @($q13Rules.ToArray()) }
    }
}

$outDir = Split-Path -Parent $Out
if ($outDir -and -not (Test-Path $outDir)) { New-Item -ItemType Directory -Force -Path $outDir | Out-Null }

$doc | ConvertTo-Json -Depth 32 | Set-Content -Path $Out -Encoding UTF8

Write-Host ("q2 规则 {0} 条；q13 规则 {1} 条；跳过 {2} 条" -f $q2Rules.Count, $q13Rules.Count, $skipped)
if ($errorRows.Count -gt 0) { $errorRows | Set-Content -Path ($Out + '.skipped.txt') -Encoding UTF8 }
Write-Host ("输出：$Out")
