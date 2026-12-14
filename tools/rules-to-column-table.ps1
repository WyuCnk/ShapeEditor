param(
    [string]$Rules = 'F:\Code\ShapezEditor\ShapeEditor\out\rules-full\strip-rules.jsonl',
    [string]$Template = 'F:\Code\ShapezEditor\ShapeEditor\tables\conditions-columns-folded.json',
    [string]$Out = 'F:\Code\ShapezEditor\ShapeEditor\out\conditions-learned.json',
    [string]$Name = 'G5-learned-v1'
)

# T4 的 strip-rules.jsonl → 列条件表 JSON
#  - q1 组 → q13 表（columns ["q1","q3"]，mirror role-swap）
#  - q2 组 → q2 表
#  - 全部 continue=true（每格一条独立规则，掩码取并集）
#  - layer Lx → strip 的第 (4-x) 位
#  - enable 特征：rule 同层 → key.enable[role]；更高层 → stripped 原子组合；更低层 → 报错跳过

$ErrorActionPreference = 'Stop'
chcp 65001 > $null
[Console]::OutputEncoding = [System.Text.UTF8Encoding]::new()

$template = Get-Content -Path $Template -Raw -Encoding UTF8 | ConvertFrom-Json
$ruleLines = Get-Content -Path $Rules -Encoding UTF8 | Where-Object { $_.Trim() }

$roles = @('self', 'nearQ0', 'farQ0', 'opposite')
$typeNames = @('empty', 'pin', 'shape', 'crystal')

$q13Rules = New-Object System.Collections.ArrayList
$q2Rules = New-Object System.Collections.ArrayList
$order = 100
$skipped = 0

function Make-Key {
    return [ordered]@{
        types = [ordered]@{ self = '*****'; nearQ0 = '*****'; farQ0 = '*****'; opposite = '*****' }
        enable = [ordered]@{ self = '*'; nearQ0 = '*'; farQ0 = '*'; opposite = '*' }
    }
}

function Atom-Type($role, $layer, $value) {
    return [ordered]@{ at = [ordered]@{ layer = "L$layer"; role = $role }; value = $value }
}

function Atom-Support($role, $layer, $flag, $value) {
    return [ordered]@{ at = [ordered]@{ layer = "L$layer"; role = $role }; flag = $flag; value = $value }
}

function Atom-Stripped($role, $layer, $value) {
    $atom = [ordered]@{ at = [ordered]@{ layer = "L$layer"; role = $role }; stripped = $true }
    if (-not $value) { $atom.negate = $true }
    return $atom
}

$result = @()
$errorRows = @()

foreach ($line in $ruleLines) {
    $r = $line | ConvertFrom-Json
    $col = [int]$r.column
    $layer = [int]$r.layer
    $type = [int]$r.type

    if ($r.mode -eq 'constant-true') {
        $conditions = @()
    }
    else {
        $conditions = New-Object System.Collections.ArrayList
        $enableSet = @{}
        $bad = $false

        foreach ($f in @($r.features)) {
            $kind = [string]$f.kind

            if ($kind -eq 'type') {
                $role = [string]$f.role
                $flayer = [int]$f.layer
                $values = @($f.values)

                if ($values.Count -eq 1) {
                    [void]$conditions.Add((Atom-Type $role $flayer $values[0]))
                }
                else {
                    $atoms = @()
                    foreach ($v in $values) { $atoms += (Atom-Type $role $flayer $v) }
                    [void]$conditions.Add([ordered]@{ any = $atoms })
                }
            }
            elseif ($kind -eq 'support') {
                $role = [string]$f.role
                $flayer = [int]$f.layer
                [void]$conditions.Add((Atom-Support $role $flayer ([string]$f.flag) ([bool]$f.value)))
            }
            elseif ($kind -eq 'seen') {
                # seen：本层是否被评估过。规则自身层 = 恒真（能求值就说明被评估过）；
                # 其他层（更高层）无法用表条件表达 ⇒ 该规则不可直接表达。
                $flayer = [int]$f.layer

                if ($flayer -eq $layer) {
                    if (-not [bool]$f.value) { $bad = $true }
                }
                else {
                    $bad = $true
                }
            }
            elseif ($kind -eq 'enable') {
                $role = [string]$f.role
                $flayer = [int]$f.layer
                $value = [bool]$f.value

                if ($flayer -eq $layer) {
                    # 同层：进 key.enable（引擎 enable = 上方每层都拆过的 AND）
                    $enableSet[$role] = $(if ($value) { '1' } else { '0' })
                }
                elseif ($flayer -gt $layer) {
                    # 更高层：enable(Y) = AND_{y>Y} stripped(role, y)
                    #   true  ⇒ all: 每层都 stripped
                    #   false ⇒ any: 存在一层没 stripped（negate）
                    $atoms = @()
                    for ($y = $flayer + 1; $y -le 4; $y++) {
                        $atoms += (Atom-Stripped $role $y $true)
                    }
                    if ($atoms.Count -eq 0) {
                        if (-not $value) { $bad = $true } # 恒 true 却要求 false ⇒ 不可表达
                    }
                    elseif ($atoms.Count -eq 1) {
                        if ($value) { [void]$conditions.Add($atoms[0]) }
                        else { [void]$conditions.Add((Atom-Stripped $role ($flayer + 1) $false)) }
                    }
                    elseif ($value) {
                        [void]$conditions.Add([ordered]@{ all = $atoms })
                    }
                    else {
                        $neg = @()
                        for ($y = $flayer + 1; $y -le 4; $y++) { $neg += (Atom-Stripped $role $y $false) }
                        [void]$conditions.Add([ordered]@{ any = $neg })
                    }
                }
                else {
                    # 更低层（未来状态）：不可表达
                    $bad = $true
                }
            }
        }

        if ($bad) {
            $skipped++
            $errorRows += ("{0}`t不可表达的 enable 特征（层 < 规则层）" -f $r.group)
            continue
        }
    }

    $order++
    $stripPos = 4 - $layer
    $strip = ''
    for ($i = 0; $i -lt 5; $i++) { $strip += $(if ($i -eq $stripPos) { '1' } else { '.' }) }

    $key = Make-Key

    if ($r.mode -ne 'constant-true') {
        foreach ($role in $enableSet.Keys) { $key.enable[$role] = $enableSet[$role] }
    }

    $rule = [ordered]@{
        id      = ("q{0}.L{1}.t{2}.learned" -f $col, $layer, $type)
        source  = ("L{0}#learned-t{1}/q{2}" -f $layer, $type, $col)
        ruleId  = ("L{0}#learned-t{1}" -f $layer, $type)
        branch  = [ordered]@{ index = 1; count = 1 }
        column  = $(if ($col -eq 1) { 'q1' } else { 'q2' })
        columns = $(if ($col -eq 1) { @('q1', 'q3') } else { @('q2') })
        mirror  = $(if ($col -eq 1) { 'role-swap' } else { $null })
        layer   = "L$layer"
        order   = $order
        continue = $true
        key     = $key
        conditions = @($conditions)
        strip   = $strip
        group   = ("learned-t{0}" -f $type)
        note    = ("阶段 D 学习规则：q{0} L{1} 类型{2}" -f $col, $layer, $type)
    }

    if ($col -eq 1) { [void]$q13Rules.Add($rule) } else { [void]$q2Rules.Add($rule) }
}

$doc = [ordered]@{
    schema = 'g5-column-table/1'
    name = $Name
    source = 'tables/conditions-r184.json'
    note = '阶段 D 由 spans 统计学习的最小规则表（--g5 minrule 产物转换）'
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
