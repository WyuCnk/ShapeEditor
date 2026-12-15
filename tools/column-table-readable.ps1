param(
    [string]$Table = 'F:\Code\ShapezEditor\ShapeEditor\tables\conditions-columns-folded.json',
    [string]$Out = 'F:\Code\ShapezEditor\ShapeEditor\docs\Bench\g5-column-table-folded-readable.md'
)

# 把列化拆 hybrid 条件表（g5-column-table/1）整理成给人读的 Markdown 表格。
# 按「列」分组（q1 / q2 / q3 / q1+q3 折叠），组内按层 L4→L0、order 升序。
# 表结构 / 语义以 docs/g5-column-table-schema.md 为准。

$ErrorActionPreference = 'Stop'
chcp 65001 > $null
[Console]::OutputEncoding = [System.Text.UTF8Encoding]::new()

$j = Get-Content -Path $Table -Raw -Encoding UTF8 | ConvertFrom-Json
$all = @()
foreach ($t in $j.tables.PSObject.Properties.Name) { foreach ($r in $j.tables.$t.rules) { $all += $r } }

$windowLayers = @($j.typeWindowOrder)

$roleCn = @{ self = '本列'; nearQ0 = '朝q0'; farQ0 = '背q0'; opposite = '对角' }
$roleLong = @{
    self = '本列（当前列）'; nearQ0 = '朝 q0 侧邻列'; farQ0 = '背 q0 侧邻列'
    opposite = '对角列（q+2，q2 表里是 q0）'
}
$typeCn = @{ T = '普通'; c = '晶体'; P = '顶针'; '.' = '空' }
$typeNameCn = @{ empty = '空'; pin = '顶针'; shape = '普通'; crystal = '晶体' }
$flagCn = @{ left = '左'; right = '右'; diagLeft = '对角左'; diagRight = '对角右' }

function LayerText([string]$l) {
    if ($l -eq 'L') { return '本行层' }
    if ($l -eq 'L-1') { return 'L-1' }
    if ($l -eq 'L+1') { return 'L+1' }
    return $l
}

function RenderNode($c) {
    if ($null -eq $c) { return '?' }
    if ($c.any) { return '(' + ((@($c.any) | ForEach-Object { RenderNode $_ }) -join ' 或 ') + ')' }
    if ($c.all) { return '(' + ((@($c.all) | ForEach-Object { RenderNode $_ }) -join ' 且 ') + ')' }
    if ($c.not) { return '非(' + (RenderNode $c.not) + ')' }
    $ly = LayerText ([string]$c.at.layer)
    $role = $roleCn[[string]$c.at.role]
    if ($c.flag) {
        $v = if ([bool]$c.value) { '真' } else { '假' }
        $f = $flagCn[[string]$c.flag]
        return "$ly $role.$f=$v"
    }
    $v = $typeNameCn[[string]$c.value]
    if ([bool]$c.negate) { return "$ly $role≠$v" }
    return "$ly $role=$v"
}

function RenderConditions($r) {
    $cs = @($r.conditions)
    if ($cs.Count -eq 0) { return '—' }
    return (($cs | ForEach-Object { RenderNode $_ }) -join ' 且 ')
}

function RenderTypes($r) {
    $parts = @()
    foreach ($role in 'self', 'nearQ0', 'farQ0', 'opposite') {
        $w = [string]$r.key.types.$role
        for ($i = 0; $i -lt $w.Length; $i++) {
            $ch = [string]$w[$i]
            if ($ch -ne '*') {
                $parts += "$($windowLayers[$i]) $($roleCn[$role])=$($typeCn[$ch])"
            }
        }
    }
    if ($parts.Count -eq 0) { return '—' }
    return ($parts -join '；')
}

function RenderEnable($r) {
    $parts = @()
    foreach ($role in 'self', 'nearQ0', 'farQ0', 'opposite') {
        $b = [string]$r.key.enable.$role
        if ($b -eq '1') { $parts += "$($roleCn[$role])上方=已拆" }
        elseif ($b -eq '0') { $parts += "$($roleCn[$role])上方=未拆" }
    }
    if ($parts.Count -eq 0) { return '—' }
    return ($parts -join '；')
}

function RenderStrip($r) {
    $s = [string]$r.strip
    for ($i = 0; $i -lt $s.Length; $i++) {
        if ($s[$i] -eq '1') { return "拆 $($windowLayers[$i])" }
    }
    return '不拆'
}

function RenderColumns($r) {
    $cols = ($r.columns -join ',')
    if ($r.mirror -eq 'role-swap') { return "$cols（镜像 role-swap）" }
    if ($r.mirror -eq 'flag-swap') { return "$cols（镜像 flag-swap）" }
    return $cols
}

function RenderContinue($r) {
    if ([bool]$r.continue) { return '继续（掩码并入）' }
    return '命中即停（整层）'
}

function Esc([string]$s) { return $s.Replace('|', '\|').Replace("`r", '').Replace("`n", ' ') }

function LayerOrder($r) { return [int](([string]$r.layer).Substring(1)) }

$lines = New-Object System.Collections.ArrayList

[void]$lines.Add('# 列化拆 hybrid 条件表（人读版）')
[void]$lines.Add('')
[void]$lines.Add('> 来源：`tables/conditions-columns-folded.json`（阶段 B 机械转换草稿，160 条折叠规则 = q2 65 条 + q13 95 条）。')
[void]$lines.Add('> 语义细节见 `docs/g5-column-table-schema.md`、`docs/g5-column-engine.md`。本文件只做可读化，不改语义。')
[void]$lines.Add('> 覆盖范围：**只列出 I2「拆 hybrid」的逐列查表规则**。denyRules 没有列化——引擎拆层循环结束后仍按 `--layer-table`（`conditions-r184.json`）跑 deny：当前 I2 只有 L3 一条 D1（L3:q2 已拆 且（L3:q1 晶体 或 L3:q3 晶体）⇒ deny:0010，返还 L3q2 及其下方同列级联拆块）；各层 default 也是层表的（L4..L0 全 `keep`）。I4 抬升同样未列化（用层表的 47 条）。')
[void]$lines.Add('> 说明：前缀裁剪版 `tables/conditions-columns-pruned.json` 语义等价（全量+镜像 behavior.hash 相同），差异是删了 42 条单列规则里 would_change=0 的谓词（557→515）；本表用未裁剪版。')
[void]$lines.Add('')
[void]$lines.Add('## 怎么读')
[void]$lines.Add('')
[void]$lines.Add('- **一行 = 一条折叠规则**（同一 order 组内多列行共享一次命中判定，一起命中或一起不命中）。')
[void]$lines.Add('- **求值顺序**：同层内按 `order` 升序逐条看；`continue=true` 命中 ⇒ 把 strip 并入本列并继续；`continue=false` 命中 ⇒ **立即结束本层扫描**（跨列生效）。')
[void]$lines.Add('- **层**：`L4` 顶 → `L0` 底；条件里的 `L` = 本行层，`L-1`/`L+1` = 相对层，`L0`…`L4` = 绝对层。')
$roleText = (($roleLong.Keys | Sort-Object | ForEach-Object { "``$($_)`` = $($roleLong[$_])" }) -join '；')
[void]$lines.Add('- **角色**：' + $roleText)
[void]$lines.Add('- **类型**（key 里的 5 字符窗口，顺序 `L4 L3 L2 L1 L0`）：`T` 普通、`c` 晶体、`P` 顶针、`.` 空、`*` 任意；表中只列非 `*` 的格。')
[void]$lines.Add('- **支撑标记**：`左 / 右 / 对角左 / 对角右`（即层表谓词里的标记1~4）。')
[void]$lines.Add('- **enable**：该角色在**本行层**「上方已拆」（初值真，逐层 &= 本层掩码）；`*` 不要求，表里只列 1/0。')
[void]$lines.Add('- **strip**：本列五格（`L4 L3 L2 L1 L0`）掩码，`1`=拆；表里已译成「拆 Lx」。')
[void]$lines.Add('- **镜像**：`role-swap` = q1/q3 同源折叠（同一条绝对断言，角色换名 self↔opposite、flag 不翻）；`flag-swap` = 翻支撑 flag。')
[void]$lines.Add('')
[void]$lines.Add('示例：`L2 本列=普通 且 L0 朝q0=顶针` = 本行层 L2 的当前列是普通图形，且 L0 层朝 q0 侧邻列是顶针。')
[void]$lines.Add('')

$sections = @(
    @{ Name = 'q1'; Title = 'q1（单列）'; Filter = { param($r) ($r.columns -join '+') -eq 'q1' }; ShowColumns = $false }
    @{ Name = 'q2'; Title = 'q2（单列）'; Filter = { param($r) ($r.columns -join '+') -eq 'q2' }; ShowColumns = $false }
    @{ Name = 'q3'; Title = 'q3（单列）'; Filter = { param($r) ($r.columns -join '+') -eq 'q3' }; ShowColumns = $false }
    @{ Name = 'q1+q3'; Title = 'q1+q3 折叠行（role-swap）'; Filter = { param($r) $r.mirror -eq 'role-swap' }; ShowColumns = $true }
)

[void]$lines.Add('## 总览（按列）')
[void]$lines.Add('')
[void]$lines.Add('| 列 | 行数 | 折叠 | 各层行数（L4 / L3 / L2 / L1 / L0） |')
[void]$lines.Add('|---|---:|---:|---|')
foreach ($s in $sections) {
    $rows = @($all | Where-Object { & $s.Filter $_ })
    $byLayer = @()
    foreach ($ly in 'L4', 'L3', 'L2', 'L1', 'L0') { $byLayer += @($rows | Where-Object { $_.layer -eq $ly }).Count }
    [void]$lines.Add(("| {0} | {1} | {2} | {3} |" -f
        $s.Name, $rows.Count, $(if ($s.Name -eq 'q1+q3') { $rows.Count } else { 0 }), ($byLayer -join ' / ')))
}
[void]$lines.Add('')
[void]$lines.Add('## 规则明细（按列分组；组内按层 L4 → L0、层内按 order 升序）')
[void]$lines.Add('')

foreach ($s in $sections) {
    $rows = @($all | Where-Object { & $s.Filter $_ } | Sort-Object { - (LayerOrder $_) }, { [int]$_.order })
    if ($rows.Count -eq 0) { continue }
    [void]$lines.Add("### $($s.Title)（$($rows.Count) 条）")
    [void]$lines.Add('')
    if ($s.ShowColumns) {
        [void]$lines.Add('| 层 | order | 组 | 作用列 | 类型键 | enable | 条件 | 拆 | 继续 | 备注 |')
        [void]$lines.Add('|---|---:|---|---|---|---|---|---|---|---|')
    }
    else {
        [void]$lines.Add('| 层 | order | 组 | 类型键 | enable | 条件 | 拆 | 继续 | 备注 |')
        [void]$lines.Add('|---|---:|---|---|---|---|---|---|---|')
    }
    foreach ($r in $rows) {
        $note = [string]$r.note
        if ($s.ShowColumns) {
            [void]$lines.Add(("| {0} | {1} | {2} | {3} | {4} | {5} | {6} | {7} | {8} | {9} |" -f
                $r.layer, $r.order, (Esc ([string]$r.group)), (Esc (RenderColumns $r)),
                (Esc (RenderTypes $r)), (Esc (RenderEnable $r)), (Esc (RenderConditions $r)),
                (Esc (RenderStrip $r)), (Esc (RenderContinue $r)), (Esc $note)))
        }
        else {
            [void]$lines.Add(("| {0} | {1} | {2} | {3} | {4} | {5} | {6} | {7} | {8} |" -f
                $r.layer, $r.order, (Esc ([string]$r.group)),
                (Esc (RenderTypes $r)), (Esc (RenderEnable $r)), (Esc (RenderConditions $r)),
                (Esc (RenderStrip $r)), (Esc (RenderContinue $r)), (Esc $note)))
        }
    }
    [void]$lines.Add('')
}

$outDir = Split-Path -Parent $Out
if ($outDir -and -not (Test-Path $outDir)) { New-Item -ItemType Directory -Force -Path $outDir | Out-Null }
[System.IO.File]::WriteAllText($Out, ($lines -join "`n") + "`n", [System.Text.UTF8Encoding]::new($false))
Write-Host ("写入 {0}（{1} 行规则）" -f $Out, $all.Count)
