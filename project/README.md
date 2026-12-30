# 融合器 · GD32H759IMK6

[Keil 工程](Fusion.uvprojx) · [固件 HEX](build/Fusion.hex) · [UDP 接口文档](docs/udp-patterns.md) · [板载连点](docs/udp-click.md) · [轨迹编号表](docs/pattern-index.csv)

**USB1 接鼠标或接收器，USB5 用数据线接电脑。** 上电默认只透传，无需网卡。要使用板载轨迹或连点，再接 USB2，通过 [F2 TRACK 协议](docs/udp-patterns.md) 或 [CLICK 协议](docs/udp-click.md) 下发配置，保持同一 UDP 源端口，每 250 ms 发送一次 `TRACK GET`。上位机保存各套参数，GD32 负责实体按键触发、连点计时、灵敏度换算和位移叠加。断线、急停或 1 秒无有效心跳时停止轨迹和连点。重连后需要重新下发配置。

内部 Flash 已包含 811 份轨迹，共 509,794 个原始点。打包文件为 [patterns.bin](firmware/patterns/patterns.bin)，其库版本为 `16918324`。该文件只含数据，下载请使用完整 HEX 或 AXF。按扇区擦除以保留抖动和触发延长设置。使用整片擦除将重置这两项设置。

本版完成了离线报文测试和 ARM 仿真，尚未上板。之前透传版本的雷蛇 HyperPolling 实测中，USB1、USB5 均协商为 480 Mb/s。

## 首次上电前

- 在嘉立创 EDA「融合器」工程中，U1 的 DeviceName 和 Description 为 `GD32H737IIK6`，资料链接指向 `GD32H759IMK6`。固件按照用户指定的 **GD32H759IMK6**、24 MHz 晶振和 600 MHz 主频构建。请先核实贴片实物和 BOM。原理图及 PCB 未改动。
- 根据 `P024C135.pdf` 第 2、3、9 页和 FPC1 实际网络，FPC1.4 是 RS/DC，经名为 `LCD_RES` 的网络接 PE8。真正的 RESET 在 **FPC1.2**，仅由 R35 上拉，PE7 的 `LCD_DC` 未连到屏。固件使用软件复位，也输出 PE7 硬复位脉冲。若冷启动白屏或偶尔不亮，先断电核对通断，确认后可把 PE7 接到 R35.1 或 FPC1.2。改版建议给屏幕提供可控硬复位。
- **USB2 的 VBUS 未接入供电**，仅连接 USB2 无法开机。USB5 提供主板供电和鼠标数据。需要使用上位机时，USB5、USB2 应接到同一台电脑。

## 五分钟首测

1. 确认实装型号后，用对应下载器将 `build/Fusion.hex` 写入片内 Flash。使用 [合并 BIN](build/Fusion.bin) 时起始地址设为 `0x08000000`。此镜像从片内 Flash 起始地址启动，未预留 bootloader。
2. 先只接 USB5 和 USB1，确认能移动、点击、松开按键、滚动滚轮。再拔插一次 USB1，确认鼠标恢复。LCD 显示 IP、UDP 端口、抖动率和开始时机。UUID 可从上位机的板卡回读区查看。仅需透传时到此即可。
3. 连接 USB2，选择新出现的 CH397A 网卡，在 Windows 手动配置下表中的 IPv4。仅修改 USB2 对应网卡。没有新增网卡时先检查供电、数据线和 CH397A 驱动。
4. 按 [UDP 接口文档](docs/udp-patterns.md) 建立会话，查询 `TRACK GET`，核对 UUID、USB 速率、可用鼠标状态和库版本。发送 `TRACK INFO 810` 可读取示例轨迹名称。
5. 按文档发送完整选轨帧，保持 250 ms 心跳，在空白桌面轻按并松开实体鼠标左键。松开后应停止叠加。发送 `STOP` 后确认 `enabled=0`。
6. 再次选轨后停止心跳，等待 1 秒，测试鼠标移动、点击和滚轮。重新查询应返回 `id=65535`。

| 项目 | 默认值 |
| --- | --- |
| 板卡静态 IPv4 | `192.168.77.1` |
| 电脑 USB2 网卡 | `192.168.77.2` |
| 子网掩码 | `255.255.255.0` |
| 网关、DNS | 留空 |
| 板卡监听端口 | UDP `4759` |

```powershell
# 在 project 目录执行，以下是可选的实板连通性测试
ping 192.168.77.1
python ../codex_tmp/tests/check_link.py 192.168.77.1 --source 192.168.77.2
```

若网段冲突，在 [fusion_net.h](firmware/net/fusion_net.h) 修改 `FUSION_IP` 后重新构建，LCD 和协议层共用此值。上位机输入目标地址后连接板卡，不会改写板卡 IP 或系统网卡设置。板卡无 DHCP、TCP 和分片重组。F2 未提供身份认证或加密，请保留为独立直连网络。

## 硬件与数据流

| 接口 | 路径 | 实现 |
| --- | --- | --- |
| USB1 | 鼠标或接收器 → USBHS0 Host | 枚举实际设备，解析 HID 报告描述符，读取中断 IN、转发 OUT |
| USB5 | USBHS1 Device ↔ Windows | 转发 HID 与厂商控制请求，保留真实 VID、PID、字符串、接口号和报告描述符 |
| USB2 | PC ↔ U3 CH397A ↔ U6 CH182D ↔ RMII ENET0 | 网卡由 U3 枚举，MCU 处理 ARP、ICMP Echo、UDP 与 F2 |
| FPC1 | SPI3 → P024C135，ILI9341V | 320×240 横屏，RGB565。首帧后仅在参数或按键选中项变化时重画下方 69 行 |

![LCD 仿真预览，抖动率 35%，开始时机 4 ms](docs/lcd-preview.png)

上图由固件仿真的 LCD 发送数据生成，显示 `TUNE SET 35 4` 后的状态。UDP 回包中的 UUIDv8 保留芯片 96 位 UID，来源见 [GD32H737/757/759 用户手册 1.10.2](https://www.gd32mcu.com/data/documents/userManual/GD32H737_757_759_User_Manual_Rev1.7.pdf#page=126)。板卡 MAC 也由 UID 派生。

LCD 使用 PE2 时钟、PE4 片选、PE6 SDA、PE8 DC、PE9 背光。PE5 与 PE6 经电阻共用 SDA，PE5 保持高阻。若屏幕倒置，可以将 [fusion_lcd.h](firmware/lcd/fusion_lcd.h) 的 `FUSION_LCD_MADCTL` 从 `0xE8` 改为 `0x28`。若颜色反相，将 `FUSION_LCD_INVERT` 改为 `0`。USB 优先启动，LCD 复位和首帧按步骤执行，每次最多发送一行，SPI 超时后放弃显示。

## 低延迟方案与限制

- MCU 使用 Cortex-M7 裸机中断和前台循环，开启 I/D Cache。两个 USB 中断同为优先级 1，先服务鼠标输入。USB1 收到报告后直接尝试提交 USB5 FIFO。USB5 忙时保留一份待发报告，暂停该端点继续取数，避免用新数据覆盖待发按键。
- ENET0 使用独立的 16 KiB 非缓存 SRAM 和 DMA，收包中断优先级 5，负责唤醒前台。前台每次最多解析一帧，等待 USB 厂商控制请求时也可处理网络。USB 原始报告无需等待网络、PC 计算或 LCD。
- 板载轨迹由 GD32 从 Flash 解码，前台在备用缓冲区预计算累计位置，并在提交时检查会话和鼠标仍然有效。USB 中断读取已准备好的位置，检查物理 HID 报告中的左右键，处理整数位移和连点边沿。只有符合触发顺序的实体按键才能启动连点。鼠标静止时可在 USB1 端点返回 NAK 后补发按键变化，补帧中的相对位移和滚轮增量清零。

- MCU 仅在有有效增量时修改相对 X/Y，按报告逻辑范围饱和。鼠标静止时可用最近一份报告保留按键、清除相对量并发送一次。没有报告模板时等待真实报告。过期或已消费的增量不会重放。上位机退出后，原始鼠标仍可透传。
- USB1 端口失能，或已提交的鼠标 IN 连续 500 ms 无任何结果时，重新枚举鼠标。静止时正常的 NAK 不会触发此恢复。USB5 挂起时停用融合，清理可识别的未交付鼠标帧，恢复时按需同步按键并清零相对量。远程唤醒还需要鼠标描述符支持且电脑明确启用。USB5 总线复位会清空各 IN FIFO。
- 两口使用片内高速 PHY，时钟和供电配置参考 [GD32H7xx USBHS 应用说明 AN117](https://www.gd32mcu.com/data/documents/applicationNote/AN117_GD32H7xx_USBHSshiyongzhuyishixiang_Rev1.0.pdf#page=6)。**两侧独立协商**。两侧同速时保留原设备的轮询间隔。高速端点 `bInterval=1` 表示每 125 µs 有一次轮询机会，实际输入报告数还取决于鼠标的设置和活动情况。
- 透传为双控制器 USB 代理。地址、EP0 包长、速度相关描述符及高速轮询间隔由代理适配。支持单配置、直连设备、接口号 0–7、端点号 1–7、单个中断包最多 64 字节、配置和控制数据最多 1024 字节。暂不支持 Hub、非零备用设置、批量或等时端点。融合要求识别到相对 X/Y 的 8、12 或 16 位字段。未识别布局时保留可转发的原始报告，禁用融合。
- 雷蛇 V2 Pro 首测参考 [Viper V2 Pro 公开枚举记录](https://github.com/openrazer/openrazer/issues/1841) 构造多接口测试数据，固件运行时读取实物描述符。仿真覆盖 90 字节 Feature 报告、非顺序接口、短包、零长包及 STALL 恢复。接收器和有线模式需分别检查。首测时先直连电脑记录 VID/PID 与雷云状态，再接入板卡核对设备、读取 DPI、修改并读回一个设置。

### 接收器可见但鼠标无输入

在 GD32H759IM 上接入雷蛇 HyperPolling（`1532:00B3`）时，若两侧均显示 480 Mb/s、`bridge.mouse_ep=1`，但移动鼠标时 `fusion_usb_diag.in_reports` 仍为 0，检查 USB1 的 `USBHS_HFT`（`0x40040404`）。故障时实测该寄存器仍为复位值 60000，主机每秒约 1250 个微帧。

[端口启用中断](vendor/usb/Source/drv_usbh_int.c) 每次按协商速度设置帧间隔。片内 PHY 高速时写入 7500（60 MHz × 125 µs），全速和低速时写入 48000（48 MHz × 1 ms）。时钟依据见 [GD32H737/757/759 用户手册 49.7.2](https://www.gd32mcu.com/data/documents/userManual/GD32H737_757_759_User_Manual_Rev1.7.pdf#page=1819)。更新厂商库后运行 [USB ARM 回归](../codex_tmp/tests/usb_arm.py)，检查速度切换和接收器的 8 字节鼠标报告。

### USB2 静置后连接不上

保留现场，先运行 [网口只读诊断](../codex_tmp/tests/net_diagnose.cmd)，重连后再运行一次。脚本记录 Windows 网卡状态及移除时间、UDP 回环和板端故障计数。`F2 1 NET GET` 不占用会话、不保活。旧固件可能返回 `ERR COMMAND`。字段与故障判断见 [网口排查说明](docs/network-diagnostics.md)。

### 如何看延迟

上位机显示的“板内转发”取自 DWT。计时从 MCU 检出 USB1 输入完成到提交 USB5，包含等待可用发送缓冲的计数。600 MHz 下 600 个 CPU 周期为 1 µs。休眠期间计数可能暂停。它不覆盖传感器、总线传输、PC 轮询和 Windows 处理。`check_link.py` 输出的是 UDP 往返时间。两者均不能替代鼠标端到端实测。

实测建议在相同回报率下，分别记录纯透传、雷云读写中、开启补偿三组数据。用双路 USB 分析仪对齐 USB1 接收和 USB5 发出的同一份报告，记录中位数、P99、最大值与丢帧情况。调试器中可观察 `fusion_usb_diag` 的 `deferrals`、`errors`、`control_failures`，以及 `fusion_net_diag` 的 `mbps`、`rx_frames`、`tx_frames`。USB2 无链路时核对 U6.7 至 PA1 的 50 MHz 参考时钟。

## LCD 参数与按键

PD3、PD4、PD5 使用内部下拉输入。松开时引脚为低电平，按下时开关接通外部 10 kΩ 上拉，引脚变为高电平。电平连续稳定 20 ms 后确认。抖动率（NOISE）默认 0%，开始时机（TRIGGER）默认 1 ms。

| 引脚 | 按下 | 持续按住 500 ms |
| --- | --- | --- |
| PD3 / KEY1 | 减少 1 个百分点或 1 ms | 每 50 ms 减少 5 个单位 |
| PD4 / KEY2 | 增加 1 个百分点或 1 ms | 每 50 ms 增加 5 个单位 |
| PD5 / KEY3 | 短按松开后切换参数 | 恢复当前参数默认值一次，松开不再切换 |

PD3、PD4 一旦读到低电平就暂停连发，松开不再额外调节。首次测试可先短按 PD4，抖动率应从 0% 变为 1%。默认值已是下限，先按 PD3 时数字不会变化。

若按键无反应，在调试器中读取 `GPIO_ISTAT(GPIOD) & 0x38`（寄存器地址 `0x58020C10`）。全部松开应为 `0x00`，单独按 SW1（PD3）、SW3（PD4）、SW4（PD5）应分别为 `0x08`、`0x10`、`0x20`。初始化后 `GPIO_PUD(GPIOD) & 0xFC0` 应为 `0xA80`，表示三个引脚均已启用内部下拉。

## F2 板载轨迹与兼容接口

板载轨迹使用 [TRACK GET、TRACK SET、TRACK INFO 和 STOP](docs/udp-patterns.md)。在 Fusion Desk V1.2 的 **板卡配置 → 板载参数** 中，可直接调节开始时机和抖动率，无需先选轨。滑块和按键共用同一份配置，LCD 自动刷新。板端只将这两项写入预留区。最后一次变更后等待 1.5 秒再保存，轨迹播放或连点期间推迟写入。请通过 `TRACK GET` 检查 `save_state`。

**[板载连点 UDP 接入说明](docs/udp-click.md)** 提供单独配置和选轨时一起下发两种方式。先发 `F2 1 TRACK GET`，再发 `F2 2 CLICK SET 1 600 20 0`。按住实体左键时，每次按下 20 ms，两次按下间随机间隔 100～105 ms。RPM 是速度上限，自动连点最短计划间隔为 80 ms。每 250 ms 用新序号发送 `TRACK GET` 保活。用 `CLICK GET` 读取状态，`CLICK TIMING` 读取计划范围和最近实际间隔。`CLICK OFF` 关闭连点并保留所选轨迹，`STOP` 同时关闭两项。连点默认关闭，配置只在当前会话中有效。

按 [TUNE 协议](docs/udp-patterns.md#tune-开始时机和抖动率) 依次发送 `F2 1 TRACK GET` 和 `F2 2 TUNE SET 35 4`，即可设置抖动率 35%、开始时机 4 ms。`F2 3 TUNE SET - 7` 仅调整开始时机，`F2 4 TUNE GET` 可回读。`TUNE` 不续期，仍使用 `TRACK GET` 保活。

屏幕分辨率和画面比例通过 [DISPLAY](docs/udp-patterns.md#display-屏幕分辨率和画面比例) 单独下发。例如建立会话后依次发送 `F2 2 DISPLAY SET 1920x1080 4:3` 和 `F2 3 DISPLAY GET`，返回 `F2 3 DISPLAY 1920x1080 4:3`。这两项仅保留在当前会话中，沿用 V8.0 的轨迹倍率。仍需使用 `TRACK GET` 保活。

### 兼容模式

下表为原有协议，适用于单独使用通用位移功能的客户端。两种模式互斥，切换前先发送 `STOP`。

每个 UDP 数据报承载一条 ASCII 命令，无换行或结尾 NUL。控制和位移共用递增的无符号 32 位序号，使用同一来源 IPv4 和 UDP 端口。

| 请求 | 行为 |
| --- | --- |
| `F2 <seq> GET` | 建立会话或读取状态，每秒保活一次 |
| `F2 <seq> ARM` | 允许会话接收位移，清空旧增量。无可融合的鼠标或挂起时返回 `ERR MOUSE` |
| `F2 <seq> MOVE <dx> <dy>` | 单向、无应答、不重发。每轴 −127 到 127，X 负左正右，Y 负上正下，`0 0` 只清空待发增量 |
| `F2 <seq> STREAM <t> <dx> <dy> ...` | 批量下发定时位移轨迹，无应答、不重发。每步含相对起始时刻的毫秒时间戳 `t`（0–65535）和两轴 −127 到 127 的位移，单包最多 160 步。板卡按 1 ms 节拍回放，一次排队的步数上限 8192 |
| `F2 <seq> STREAM FLUSH` | 清空板端尚未回放的轨迹队列并返回状态应答，会话已启用时才会生效 |
| `F2 <seq> STOP` | 禁用融合并清空待发增量，允许其他来源发送急停 |
| `F2 ECHO ` 后接 0–1464 字节二进制 | 原样回复整个 UDP 载荷，不参与控制会话 |
| `F2 <seq> NET GET` | [网口只读诊断](docs/network-diagnostics.md)，不使用控制会话的序号和心跳 |

```text
F2 <seq> OK <uuid> <enabled> <attached> <vid> <pid> <usb1_mbps> <usb5_mbps> <last_cycles> <max_cycles>
F2 <seq> ERR <code>
```

`enabled` 是接收许可，`attached` 表示已配置并识别可融合的鼠标报告。数值均为十进制，含 VID/PID。启用时锁定会话来源。只保留最新合法位移，丢弃重复及乱序位移。位移自板端解析接收起等待达到 15 ms 就丢弃，无法识别抵达板卡之前的网络滞留时间。兼容模式在 3.5 秒无有效保活时自动禁用。已提交 USB 的报告无法撤回。

`MOVE` 与 `STREAM` 都要求会话已通过 `GET` 建立并收到 `ARM` 确认（`enabled=1`）。`STREAM` 队列以收到第一批数据时的板卡毫秒时钟为起点，到期步进会合入 1 ms 节拍的下一次鼠标报告；鼠标静止时由板卡合成同报告率的上报帧，保持自然节奏。单次节拍累计超过 127 的位移会饱和到 ±127 并在后续节拍中补齐。轨迹首步时间戳为 0 时视为一条新轨迹，会先丢弃上一轮尚未回放的尾段。

## 轨迹库维护

Keil 和 `build.py` 直接链接已有的 [轨迹库](firmware/patterns/patterns.bin)，不需要上位机或原始 JSON。修改轨迹库时，可从 `project` 目录运行以下独立打包命令。需要 .NET Framework 4，输入为包含分类子目录的轨迹源目录。正常编译固件无需运行打包器。

```powershell
# 用实际源目录替换示例路径。第一条更新二进制库和 CSV，第二条只比对
.\tools\pack_patterns.cmd "D:\patterns"
.\tools\pack_patterns.cmd "D:\patterns" --check
```

更新后在 Keil 选择 Rebuild，使用新的 HEX，并将配套 [编号表](docs/pattern-index.csv) 交给上位机维护者。轨迹库存储的是解析后的时间、累计 X/Y 和相对路径。单条原始点数上限 12,474，库区上限 3,264 KiB。[容量评估](docs/pattern-capacity.md) 保留了前期测量过程，实际地址分配见 [Fusion.sct](firmware/Fusion.sct)。

## 编译与离线验证

打开 `Fusion.uvprojx`，选择 Target **Fusion**，使用 Arm Compiler 6.24 重建。[编译日志](build/log/Fusion-Fusion-rebuild.log)、[调试 AXF](build/Fusion.axf) 和 HEX 位于 `build` 下。下载时如缺少设备或 Flash 算法，可安装兆易创新 [GD32H73x_75x AddOn](https://www.gd32mcu.com/en/download/7?kw=GD32H7) 并选择 GD32H759IM 对应的 3840 KiB 算法。工程包含 [GD32H73x_75x 固件库](https://github.com/GigaDevice-GD32-MCU/GD32H73x_75x_Firmware_Library) 所需源码及 CMSIS。参见 [GigaDevice 许可](vendor/LICENSE) 和 [CMSIS 许可](vendor/CMSIS/LICENSE.TXT)。USB 底层为适配本工程修改过的版本。

```powershell
# 另一种构建方式。读取同一个 uvprojx，输出 build/ac6 下的 AXF、HEX 和 BIN
python build.py
# 若工具链未在 PATH 中，可显式指定
python build.py --toolchain "D:\Keil 5\ARM\ARMCLANG\bin"
```

### 离线验证

附加测试和输出位于工作区的 `../codex_tmp`，不参与固件编译。回归脚本使用 Python 3、MinGW GCC、Unicorn 2.1.4 和 pyelftools。从 `project` 执行下列命令。

```powershell
python ../codex_tmp/tests/net_frames.py
python ../codex_tmp/tests/track_frames.py
python ../codex_tmp/tests/display_frames.py
python ../codex_tmp/tests/tune_frames.py
python ../codex_tmp/tests/net_arm.py build/Fusion.axf
python ../codex_tmp/tests/usb_arm.py build/Fusion.axf
python ../codex_tmp/tests/lcd_arm.py build/Fusion.axf
python ../codex_tmp/tests/preferences_arm.py build/Fusion.axf
python ../codex_tmp/tests/pattern_arm.py build/Fusion.axf
```

这些测试使用固件代码、仿真外设和原始采样参考值。Unicorn 的 Cortex-M7 模型未实现全部双精度指令，测试在支持 FPv5 的 ARM MAX 模型中执行同一 AXF 的轨迹计算函数，USB 和网络通路使用 Cortex-M7 模型。物理总线、Flash 擦写和 8 kHz 负载下的实机时延需要下载后确认。
