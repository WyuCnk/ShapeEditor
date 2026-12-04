# ShapeBench 搜索基准对比结果（i5-12400F 机器）

## 机器
- CPU：12th Gen Intel(R) Core(TM) i5-12400F，2500 MHz
- 物理核 / 逻辑核：6 / 12
- 内存：63.85 GB
- 磁盘：F: 1407.7 GB 总量，270.7 GB 可用（输出写入 F:）
- OS：Windows 11 家庭版 单语言版，10.0.26200（25H2）
- .NET：SDK 10.0.303
- commit：5b9679fe10b135f07751fef4233bcfb8bd024bd6
- 构建：dotnet build ShapeEditor.Cli -c Release -m:1 -nodeReuse:false，60 秒，0 警告 0 错误

## 4q4l（约 200 万条）
| 模式 | 墙钟 | CPU | Peak Private | Peak WS | Managed | GC 暂停 | visited |
|---|---|---|---|---|---|---|---|
| hash-serial | 0:52.2 | 0:51.9 | 101.48 MB | 121.20 MB | 79.63 MB | 0.001 s | 24.10 MB |
| bitset-par8 | 0:20.6 | 0:56.1 | 131.58 MB | 152.83 MB | 109.64 MB | 0.012 s | 8.49 MB |

搜索阶段（不含落盘）：
- hash-serial：墙钟 0:51.9，CPU 0:51.6，Peak Private 85.18 MB，Peak WS 105.13 MB，Managed 63.80 MB，GC Gen0=2 Gen1=2 Gen2=2
- bitset-par8：墙钟 0:20.3，CPU 0:55.9，Peak Private 116.21 MB，Peak WS 137.20 MB，Managed 93.80 MB，GC Gen0=9 Gen1=4 Gen2=2

## 4q5l（251,177,410 条）
| 模式 | 墙钟 | CPU | Peak Private | Peak WS | Managed | GC 暂停 | visited |
|---|---|---|---|---|---|---|---|
| hash-serial | 1:17:24.5 | 1:16:24.6 | 11.49 GB | 11.38 GB | 10.03 GB | 0.005 s | 3.01 GB |
| bitset-par8 | 0:27:45.1 | 1:16:56.1 | 8.66 GB | 8.59 GB | 7.92 GB | 2.116 s | 937.94 MB |

搜索阶段（不含落盘）：
- hash-serial：墙钟 1:16:55.9，CPU 1:15:56.6，Peak Private 9.60 GB，Peak WS 9.51 GB，Managed 8.16 GB，GC Gen0=14 Gen1=5 Gen2=5
- bitset-par8：墙钟 0:27:16.5，CPU 1:16:27.9，Peak Private 6.77 GB，Peak WS 6.72 GB，Managed 6.05 GB，GC Gen0=237 Gen1=130 Gen2=9

## 计数核对
| 配置 | 遍历数 | corners | halves | shapes |
|---|---|---|---|---|
| 4q4l hash-serial | 349,728,289 | 152 | 8,148 | 2,002,457 |
| 4q4l bitset-par8 | 349,728,289 | 152 | 8,148 | 2,002,457 |
| 4q5l hash-serial | 26,933,274,584 | 476 | 67,674 | 251,177,410 |
| 4q5l bitset-par8 | 26,933,274,584 | 476 | 67,674 | 251,177,410 |

两种模式计数一致；4q5l 与 CLI 内置参考（遍历 26,933,274,584 / corners 476 / halves 67,674 / shapes 251,177,410）一致。

## SHA256（6 个文件，每模式各一份）

### A1 4q4l hash-serial（run\4q4l-hash\grouped）
```
corners-raw.bin                  1216 7CE489406C07AAE5C46A57419C1C07B9516CFB42FB811C72642AD7DF8B414A4B
halves-raw.bin                  65184 18FE80608A4FDB3E3509DFF734F9DA856C919AE4EF1C4048F4E548B69E3A1F32
shapes-raw.bin               16019656 FB6AB84CE51FD4145ABB407606B0BD8A2BF49937CF0A3141B82C349CA67DD73E
corners.bin                      1252 6BA4504EEF66B72E2D86508A9B6A176B656F3D2946E56CC85D689122E9ED0B0A
halves.bin                      65220 94E9E0C8C6BCD56024F56198BA66F82F547197272224EE4E89F4C13722DBEDA3
unswappable-shapes.bin       16019692 F312B47178F673D984106BF845B6398AD179B42A7297D35B0046021DD28A8CA6
```

### B1 4q4l bitset-par8（run\4q4l-bp\grouped）
```
corners-raw.bin                  1216 7CE489406C07AAE5C46A57419C1C07B9516CFB42FB811C72642AD7DF8B414A4B
halves-raw.bin                  65184 18FE80608A4FDB3E3509DFF734F9DA856C919AE4EF1C4048F4E548B69E3A1F32
shapes-raw.bin               16019656 FB6AB84CE51FD4145ABB407606B0BD8A2BF49937CF0A3141B82C349CA67DD73E
corners.bin                      1252 6BA4504EEF66B72E2D86508A9B6A176B656F3D2946E56CC85D689122E9ED0B0A
halves.bin                      65220 94E9E0C8C6BCD56024F56198BA66F82F547197272224EE4E89F4C13722DBEDA3
unswappable-shapes.bin       16019692 F312B47178F673D984106BF845B6398AD179B42A7297D35B0046021DD28A8CA6
```

### A2 4q5l hash-serial（run\4q5l-hash\grouped）
```
corners-raw.bin                  3808 ACF578FA8BC4A10557F0D67099287402D6FA9DF1BB81DC20CAD92FF30936CE2C
halves-raw.bin                 541392 1F9B62C460DFDFD46D683BA5F97A301F7070C37F24834C5C200F7136B0B27E1C
shapes-raw.bin             2009419280 4D6D59172D99CF8205D914E985EDD710E2EA1395FC05DCFC4B86490DB0D33381
corners.bin                      3844 7153A0A60D58A40545DC10022B9B7E8C42475B3C6C52D94C29333FE68260CC79
halves.bin                     541428 524DD3E006427FC392C856AEA94ACFABA7D0626A10495979F0E79196FC44E7ED
unswappable-shapes.bin     2009419316 12FB4B909F755B6011D1C7A6416B2C3271855770E4E60FCB5412D86D58E51435
```

### B2 4q5l bitset-par8（run\4q5l-bp\grouped）
```
corners-raw.bin                  3808 ACF578FA8BC4A10557F0D67099287402D6FA9DF1BB81DC20CAD92FF30936CE2C
halves-raw.bin                 541392 1F9B62C460DFDFD46D683BA5F97A301F7070C37F24834C5C200F7136B0B27E1C
shapes-raw.bin             2009419280 312D19E7E3D9A685FD3302873BA514D253643F5308B289BBC715EF91E48F1565
corners.bin                      3844 7153A0A60D58A40545DC10022B9B7E8C42475B3C6C52D94C29333FE68260CC79
halves.bin                     541428 524DD3E006427FC392C856AEA94ACFABA7D0626A10495979F0E79196FC44E7ED
unswappable-shapes.bin     2009419316 12FB4B909F755B6011D1C7A6416B2C3271855770E4E60FCB5412D86D58E51435
```

## 备注
1. 四组按 A1 → B1 → A2 → B2 串行执行，同一台机器、同一份 Release 构建、同一 commit。
2. 峰值内存全程远低于 24 GB 中止线；外部 1 秒采样峰值：A1 85.1 MB、B1 80.6 MB、A2 11,766 MB、B2 8,869 MB（与 CLI 自报一致）。
3. 磁盘：D: 仅 3.3 GB 可用，故输出改写 F:（270.7 GB 可用），四组共约 8.4 GB。
4. CLI 的 CPU 行对并行模式仍打印"（单线程）"字样，是标签硬编码；实际 CPU 时间大于墙钟（并行模式平均约 2.7–3.2 核）。
5. 环境侧：DSH 沙箱曾因工作区缺少"取得所有权"权限无法启动，已按诊断脚本修复并回滚记录留存（F:\Code\dsh-acl-report）。
6. 网络侧：GitHub 直连不可达、本机 FlClash 代理节点不通，克隆经镜像 ghproxy.net 完成；沙箱内 HTTPS 因 TLS 凭据限制不可用。
7. 日志：CLI 输出为 UTF-8；memory-log 每 30 秒一行，均在 run\<name>\memory-log.txt。
