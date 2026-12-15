param(
    [string]$Rules = 'F:\Code\ShapezEditor\ShapeEditor\out\rules-full\strip-rules.jsonl',
    [string]$Template = 'F:\Code\ShapezEditor\ShapeEditor\tables\conditions-columns-folded.json',
    [string]$Out = 'F:\Code\ShapezEditor\ShapeEditor\out\conditions-learned.json',
    [string]$Name = 'G5-learned-v1',
    [switch]$FoldFlagSwap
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

foreach ($line in $ruleLines) {
    $r = $line | ConvertFrom-Json
    $col = [int]$r.column
    $layer = [int]$r.layer
    $type = [int]$r.type
    $ruleNo = [int]$r.rule

    $conditions = New-Object System.Collections.ArrayList
    $enableSet = @{}
    $bad = $false

    # 组自身类型约束（规则必须带）
    [void]$conditions.Add((Atom-Type 'self' $layer $typeNames[$type]))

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
    if ($FoldFlagSwap -and $col -eq 1) {
        # 折叠 q1/q3 的规则：拆成两条单列行 —— q1 行原条件，q3 行 flag 翻转的镜像条件。
        $cols = @('q1')
        $mirrorValue = $null
    }

    $rule = [ordered]@{
        id      = ("q{0}.L{1}.t{2}.r{3}.learned" -f $col, $layer, $type, $ruleNo)
        source  = ("L{0}#learned-t{1}#r{2}/q{3}" -f $layer, $type, $ruleNo, $col)
        ruleId  = ("L{0}#learned-t{1}#r{2}" -f $layer, $type, $ruleNo)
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
        group   = ("learned-t{0}#r{1}" -f $type, $ruleNo)
        note    = ("拆 hybrid 学习规则（优先级链第 {0} 条）：q{1} L{2} 类型{3}" -f $ruleNo, $col, $layer, $type)
    }

    if ($col -eq 2) {
        [void]$q2Rules.Add($rule)
    }
    else {
        [void]$q13Rules.Add($rule)
    }

    # 折叠组再追加一条 q3 镜像行（同一份条件，只把支撑 flag 翻过来）。
    if ($FoldFlagSwap -and $col -eq 1) {
        $flipped = New-Object System.Collections.ArrayList

        foreach ($c in @($conditions)) {
            if ($c.Contains('flag')) {
                $atom = [ordered]@{
                    at    = $c['at']
                    flag  = (Switch-Flag ([string]$c['flag']))
                    value = $c['value']
                    from  = $c['from']
                }
                [void]$flipped.Add($atom)
            }
            else {
                [void]$flipped.Add($c)
            }
        }

        $order++
        $twin = [ordered]@{
            id      = ("q3.L{0}.t{1}.r{2}.mirror" -f $layer, $type, $ruleNo)
            source  = ("L{0}#learned-t{1}#r{2}/q3-mirror" -f $layer, $type, $ruleNo)
            ruleId  = ("L{0}#learned-t{1}#r{2}#mirror" -f $layer, $type, $ruleNo)
            branch  = [ordered]@{ index = 1; count = 1 }
            column  = 'q3'
            columns = @('q3')
            mirror  = $null
            layer   = "L$layer"
            order   = $order
            continue = $true
            key     = Make-Key
            conditions = @($flipped.ToArray())
            strip   = $strip
            group   = ("learned-t{0}#r{1}#mirror" -f $type, $ruleNo)
            note    = ("拆 hybrid 学习规则的 q3 镜像行（第 {0} 条）：q3 L{1} 类型{2}" -f $ruleNo, $layer, $type)
        }

        foreach ($role in $enableSet.Keys) { $twin.key.enable[$role] = $enableSet[$role] }

        [void]$q13Rules.Add($twin)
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
