const crystalBandCache = new Map();

window.shapeGrid = {
    init: function (canvas, dotNetObject) {
        let resizeTimer;

        window.addEventListener("resize", function () {
            clearTimeout(resizeTimer);

            resizeTimer = setTimeout(function () {
                dotNetObject.invokeMethodAsync(
                    "OnCanvasResize");
            }, 100);
        });

        canvas._shapeGridDotNet = dotNetObject;
        canvas._shapeGridPointers = new Map();

        canvas.addEventListener("pointerdown", function (event) {
            if (event.button !== undefined &&
                event.button !== 0) {
                return;
            }

            canvas.setPointerCapture(event.pointerId);

            canvas._shapeGridPointers.set(
                event.pointerId,
                {
                    x: event.offsetX,
                    y: event.offsetY
                });

            const pointers =
                Array.from(canvas._shapeGridPointers.values());

            if (pointers.length >= 2) {
                const gesture =
                    getGestureInfo(pointers[0], pointers[1]);

                dotNetObject.invokeMethodAsync(
                    "OnCanvasTransformStart",
                    gesture.distance,
                    gesture.centerX,
                    gesture.centerY);
            }
            else {
                dotNetObject.invokeMethodAsync(
                    "OnCanvasPointerDown",
                    event.pointerId,
                    event.offsetX,
                    event.offsetY,
                    pointers.length);
            }
        });

        canvas.addEventListener("pointermove", function (event) {
            if (!canvas._shapeGridPointers.has(
                event.pointerId)) {
                return;
            }

            canvas._shapeGridPointers.set(
                event.pointerId,
                {
                    x: event.offsetX,
                    y: event.offsetY
                });

            const pointers =
                Array.from(canvas._shapeGridPointers.values());

            if (pointers.length >= 2) {
                const gesture =
                    getGestureInfo(pointers[0], pointers[1]);

                dotNetObject.invokeMethodAsync(
                    "OnCanvasTransform",
                    gesture.distance,
                    gesture.centerX,
                    gesture.centerY);
            }
            else {
                dotNetObject.invokeMethodAsync(
                    "OnCanvasPointerMove",
                    event.pointerId,
                    event.offsetX,
                    event.offsetY,
                    pointers.length);
            }
        });

        canvas.addEventListener("pointerup", function (event) {
            canvas._shapeGridPointers.delete(
                event.pointerId);

            const pointers =
                Array.from(canvas._shapeGridPointers.values());

            dotNetObject.invokeMethodAsync(
                "OnCanvasPointerUp",
                event.pointerId,
                event.offsetX,
                event.offsetY,
                pointers.length);
        });

        canvas.addEventListener("pointercancel", function (event) {
            canvas._shapeGridPointers.delete(
                event.pointerId);

            dotNetObject.invokeMethodAsync(
                "OnCanvasPointerUp",
                event.pointerId,
                event.offsetX,
                event.offsetY,
                canvas._shapeGridPointers.size);
        });
    },

    render: function (canvas, state) {
        const columns = state.columns;
        const rows = state.rows;
        const cells = state.cells;

        const viewWidth = canvas.clientWidth;
        const viewHeight = canvas.clientHeight;

        if (viewWidth <= 0 || viewHeight <= 0 || columns <= 0 || rows <= 0) {
            return;
        }

        /*
         * 主题常量来自 ShapeEditor.Core（见 ShapeThemeData），
         * 这里只保留一份兜底默认值，正常情况下不会用到。
         */
        const theme = resolveTheme(state);

        const baseCellWidth = theme.cellWidth;
        const baseCellHeight = theme.cellHeight;
        const margin = theme.fitMargin;

        const fitScale = Math.min(
            (viewWidth - margin * 2) / (columns * baseCellWidth),
            (viewHeight - margin * 2) / (rows * baseCellHeight),
            theme.maxFitScale
        );

        const cellScale = Math.max(0.05, fitScale);
        const cellWidth = baseCellWidth * cellScale;
        const cellHeight = baseCellHeight * cellScale;

        const gridWidth = columns * cellWidth;
        const gridHeight = rows * cellHeight;

        // 这是矩阵在视口内的基础居中位置，不包含用户平移。
        const originX = (viewWidth - gridWidth) / 2;
        const originY = (viewHeight - gridHeight) / 2;

        const dpr = window.devicePixelRatio || 1;
        canvas.width = Math.round(viewWidth * dpr);
        canvas.height = Math.round(viewHeight * dpr);

        const ctx = canvas.getContext("2d");
        if (!ctx) {
            return;
        }

        ctx.setTransform(dpr, 0, 0, dpr, 0, 0);
        ctx.fillStyle = "#FFFFFF";
        ctx.fillRect(0, 0, viewWidth, viewHeight);

        const panX = state.panX || 0;
        const panY = state.panY || 0;
        const zoom = state.zoom || 1;

        // C# 命中检测需要与绘制完全相同的单元格尺寸和基础原点。
        canvas._shapeGridDotNet?.invokeMethodAsync(
            "OnCanvasMetrics",
            cellWidth,
            cellHeight,
            originX,
            originY
        );

        ctx.save();
        ctx.translate(originX + panX, originY + panY);
        ctx.scale(zoom, zoom);

        for (let row = 0; row < rows; row++) {
            for (let column = 0; column < columns; column++) {
                const cell = cells[row * columns + column];

                drawCell(
                    ctx,
                    cell,
                    column * cellWidth,
                    row * cellHeight,
                    cellWidth,
                    cellHeight,
                    theme,
                    state.language
                );
            }
        }

        drawGrid(ctx, rows, columns, cellWidth, cellHeight, theme);

        // 粘连组只描边、不填充；顶针格不描边。
        drawAdhesion(ctx, state, 0, 0, cellWidth, cellHeight);

        if (state.selectedLayer !== null && state.selectedPart !== null) {
            drawSelectedCell(
                ctx,
                state,
                state.selectedLayer,
                state.selectedPart,
                cellWidth,
                cellHeight,
                theme
            );
        }

        ctx.restore();
    },

    /*
     * 画布刚插入 DOM 时可能还没有布局尺寸，
     * 等到尺寸出现后再绘制，避免首帧空白。
     */
    renderWhenSized: function (canvas, state) {
        let attempts = 0;

        function attempt() {
            if (!canvas.isConnected) {
                return;
            }

            if (canvas.clientWidth > 0 &&
                canvas.clientHeight > 0) {
                window.shapeGrid.render(canvas, state);
                return;
            }

            attempts++;

            if (attempts < 20) {
                window.requestAnimationFrame(attempt);
            }
        }

        attempt();
    },

    downloadPng: function (canvas, fileName) {
        canvas.toBlob(function (blob) {
            if (!blob) {
                return;
            }

            const url =
                URL.createObjectURL(blob);

            const link =
                document.createElement("a");

            link.href = url;
            link.download = fileName;
            link.style.display = "none";

            document.body.appendChild(link);
            window.shapeGridSaveOrShare(link, fileName);
            link.remove();

            URL.revokeObjectURL(url);
        }, "image/png");
    },

    downloadFullPng: async function (state, fileName) {
        const canvas =
            createFullImageCanvas(state);

        const blob =
            await canvasToBlob(canvas);

        const url =
            URL.createObjectURL(blob);

        const link =
            document.createElement("a");

        link.href = url;
        link.download = fileName;
        link.style.display = "none";

        document.body.appendChild(link);
        window.shapeGridSaveOrShare(link, fileName);
        link.remove();

        URL.revokeObjectURL(url);
    },

    shareFullPng: async function (state, fileName, title) {
        const canvas =
            createFullImageCanvas(state);

        const blob =
            await canvasToBlob(canvas);

        const file =
            new File(
                [blob],
                fileName,
                {
                    type: "image/png"
                });

        if (navigator.share &&
            navigator.canShare &&
            navigator.canShare({
                files: [file]
            })) {
            try {
                await navigator.share({
                    title: title,
                    text: title,
                    files: [file]
                });
            }
            catch (error) {
                if (error.name !== "AbortError") {
                    throw error;
                }
            }

            return;
        }

        const url =
            URL.createObjectURL(blob);

        const link =
            document.createElement("a");

        link.href = url;
        link.download = fileName;
        link.style.display = "none";

        document.body.appendChild(link);
        window.shapeGridSaveOrShare(link, fileName);
        link.remove();

        URL.revokeObjectURL(url);
    },
};

function createFullImageCanvas(state) {
    const theme = resolveTheme(state);

    const cellWidth = theme.exportCellWidth;
    const cellHeight = theme.exportCellHeight;

    const width =
        state.columns * cellWidth;

    const height =
        state.rows * cellHeight;

    const maxImageSide = theme.maxExportSide;

    if (width > maxImageSide ||
        height > maxImageSide) {
        throw new Error(
            `图片尺寸过大：${width} × ${height}`);
    }

    const dpr =
        window.devicePixelRatio || 1;

    const canvas =
        document.createElement("canvas");

    canvas.width =
        Math.round(width * dpr);

    canvas.height =
        Math.round(height * dpr);

    canvas.style.width =
        `${width}px`;

    canvas.style.height =
        `${height}px`;

    const ctx =
        canvas.getContext("2d");

    ctx.setTransform(
        dpr,
        0,
        0,
        dpr,
        0,
        0);

    ctx.fillStyle = "#FFFFFF";
    ctx.fillRect(
        0,
        0,
        width,
        height);

    for (let row = 0;
        row < state.rows;
        row++) {
        for (let column = 0;
            column < state.columns;
            column++) {
            const index =
                row * state.columns + column;

            const cell =
                state.cells[index];

            drawCell(
                ctx,
                cell,
                column * cellWidth,
                row * cellHeight,
                cellWidth,
                cellHeight,
                theme,
                state.language);
        }
    }

    drawGrid(
        ctx,
        state.rows,
        state.columns,
        cellWidth,
        cellHeight,
        theme);

    // 导出图同样画粘连组描边（开关随页面设置）。
    drawAdhesion(ctx, state, 0, 0, cellWidth, cellHeight);

    return canvas;
}

function drawCell(ctx, cell, x, y, width, height, theme, language) {
    if (cell.type === "empty") {
        ctx.fillStyle = "#FFFFFF";
        ctx.fillRect(x, y, width, height);
        return;
    }

    if (cell.type === "pin") {
        /*
         * 顶针：白底 + 居中的黑色竖条（宽 = 格宽 × 1/3，贯穿整格高度）。
         * 顶针不画字、也不参与中英文切换，三端与导出图保持一致。
         */
        ctx.fillStyle = "#FFFFFF";
        ctx.fillRect(x, y, width, height);

        drawPinBar(ctx, x, y, width, height, theme);

        return;
    }

    const color =
        getColor(cell.colorCode, theme);

    if (cell.type === "crystal") {
        drawCrystalBands(
            ctx,
            cell.colorCode,
            color,
            x,
            y,
            width,
            height,
            theme);

        drawLightBorder(
            ctx,
            x,
            y,
            width,
            height,
            theme);
    }
    else {
        ctx.fillStyle = color;
        ctx.fillRect(x, y, width, height);

        drawLightBorder(
            ctx,
            x,
            y,
            width,
            height,
            theme);
    }

    drawCellGlyph(
        ctx,
        cell,
        x,
        y,
        width,
        height,
        cell.colorCode === "k"
            ? "#FFFFFF"
            : "#000000",
        language);
}

/*
 * 顶针黑条：白色格底上居中画一条黑色竖条，宽 = 格宽 × pinBarRatio（默认 1/3）。
 * 与 WPF 的 ShapeTheme.GetPinBar / MAUI 的 DrawPin 同一条规则。
 */
function drawPinBar(ctx, x, y, width, height, theme) {
    const ratio =
        theme && theme.pinBarRatio > 0
            ? theme.pinBarRatio
            : 1 / 3;

    const barWidth =
        width * ratio;

    ctx.fillStyle = "#000000";

    ctx.fillRect(
        x + (width - barWidth) / 2,
        y,
        barWidth,
        height);
}

/*
 * 粘连组调色板：10 色，组号取模。与 Presentation 的 AdhesionGroups.Palette 一致。
 */
const ADHESION_PALETTE = [
    "#2F6FE0",
    "#F08A24",
    "#2E9E5B",
    "#8E44D0",
    "#D8423B",
    "#17A2B8",
    "#8B5A2B",
    "#E0569B",
    "#D4A017",
    "#6B7280"
];

function adhesionColor(group) {
    if (group <= 0) {
        return null;
    }

    return ADHESION_PALETTE[(group - 1) % ADHESION_PALETTE.length];
}

/*
 * 描边线宽：以 2px 为基准，随单元格尺寸轻微自适应（30px 格 ≈ 2px，导出格 ≈ 3px）。
 */
function adhesionLineWidth(width, height) {
    return Math.max(
        2,
        Math.min(
            3.5,
            Math.min(width, height) * 0.025));
}

/*
 * 一个邻居是否构成「组边界」：越界、空、顶针、或属于不同组都算边界。
 */
function isAdhesionBoundary(state, row, column, group) {
    if (row < 0 ||
        row >= state.rows ||
        column < 0 ||
        column >= state.columns) {
        return true;
    }

    const neighbour =
        state.cells[row * state.columns + column];

    if (!neighbour ||
        neighbour.type === "empty" ||
        neighbour.type === "pin") {
        return true;
    }

    return (neighbour.group || 0) !== group;
}

/*
 * 粘连组描边：只画每个非空、非顶针格子的「组边界」边，不填充、组内部不画。
 * 顶针所在格不描边；左右环绕（q3 ↔ q0）按同一组处理。
 */
function drawAdhesion(ctx, state, originX, originY, cellWidth, cellHeight) {
    if (!state ||
        !state.adhesion ||
        !state.cells ||
        state.columns <= 0 ||
        state.rows <= 0) {
        return;
    }

    const lineWidth =
        adhesionLineWidth(cellWidth, cellHeight);

    ctx.save();

    ctx.lineWidth = lineWidth;
    ctx.lineCap = "butt";

    for (let row = 0; row < state.rows; row++) {
        for (let column = 0; column < state.columns; column++) {
            const cell =
                state.cells[row * state.columns + column];

            if (!cell ||
                cell.type === "empty" ||
                cell.type === "pin") {
                continue;
            }

            const group = cell.group || 0;

            if (group <= 0) {
                continue;
            }

            const color = adhesionColor(group);

            if (!color) {
                continue;
            }

            const x = originX + column * cellWidth;
            const y = originY + row * cellHeight;

            const half = lineWidth / 2;

            // 左右邻居按环绕处理：列 0 的左边是最后一列。
            const leftColumn =
                column === 0 ? state.columns - 1 : column - 1;

            const rightColumn =
                (column + 1) % state.columns;

            ctx.strokeStyle = color;

            if (isAdhesionBoundary(state, row, leftColumn, group)) {
                ctx.beginPath();
                ctx.moveTo(x + half, y);
                ctx.lineTo(x + half, y + cellHeight);
                ctx.stroke();
            }

            if (isAdhesionBoundary(state, row, rightColumn, group)) {
                const rightX = x + cellWidth - half;

                ctx.beginPath();
                ctx.moveTo(rightX, y);
                ctx.lineTo(rightX, y + cellHeight);
                ctx.stroke();
            }

            if (isAdhesionBoundary(state, row - 1, column, group)) {
                ctx.beginPath();
                ctx.moveTo(x, y + half);
                ctx.lineTo(x + cellWidth, y + half);
                ctx.stroke();
            }

            if (isAdhesionBoundary(state, row + 1, column, group)) {
                const bottomY = y + cellHeight - half;

                ctx.beginPath();
                ctx.moveTo(x, bottomY);
                ctx.lineTo(x + cellWidth, bottomY);
                ctx.stroke();
            }
        }
    }

    ctx.restore();
}

/*
 * 单元格字形：中文 图 / 晶，English S / c；顶针和空格不画字。
 * 优先使用 C# 端按当前语言算好的 cell.text，旧快照没有该字段时按 language 现算。
 */
function cellGlyph(cell, language) {
    if (cell.text &&
        cell.text.length > 0) {
        return cell.text;
    }

    if (cell.type === "pin") {
        return "";
    }

    const english =
        language === "en";

    if (cell.type === "crystal") {
        return english ? "c" : "晶";
    }

    if (cell.type === "shape") {
        return english ? "S" : "图";
    }

    return "";
}

function drawCellGlyph(
    ctx,
    cell,
    x,
    y,
    width,
    height,
    color,
    language) {
    const glyph =
        cellGlyph(cell, language);

    if (!glyph) {
        return;
    }

    const fontSize =
        Math.max(
            14,
            Math.min(
                72,
                Math.min(width, height) * 0.46));

    ctx.font = `bold ${fontSize}px "Microsoft YaHei", "Noto Sans CJK SC", "Noto Sans SC", sans-serif`;

    ctx.fillStyle = color;

    ctx.textAlign = "center";
    ctx.textBaseline = "middle";

    ctx.fillText(
        glyph,
        x + width / 2,
        y + height / 2);
}

function drawCrystalBands(
    ctx,
    colorCode,
    baseColor,
    x,
    y,
    width,
    height,
    theme) {
    const colors =
        getCrystalBands(theme, colorCode, baseColor);

    const bandWidth =
        width / colors.length;

    for (let i = 0; i < colors.length; i++) {
        ctx.fillStyle = colors[i];

        const bandX =
            x + i * bandWidth;

        const actualWidth =
            i === colors.length - 1
                ? x + width - bandX
                : bandWidth;

        ctx.fillRect(
            bandX,
            y,
            actualWidth,
            height);
    }
}

/*
 * 晶体条带优先取 Core 计算好的颜色；
 * 只有主题数据缺失时才在浏览器里现算。
 */
function getCrystalBands(theme, colorCode, baseColor) {
    if (theme &&
        theme.crystalBands &&
        theme.crystalBands[colorCode]) {
        return theme.crystalBands[colorCode];
    }

    return createCrystalBands(baseColor);
}

function createCrystalBands(baseColor) {
    if (crystalBandCache.has(baseColor)) {
        return crystalBandCache.get(baseColor);
    }

    const rgb = hexToRgb(baseColor);

    const edge =
        adjustColor(rgb, 0.82);

    const shoulder =
        mixWithWhite(rgb, 0.12);

    const highlight =
        mixWithWhite(rgb, 0.34);

    const bands = [
        rgbToHex(edge),
        rgbToHex(rgb),
        rgbToHex(shoulder),
        rgbToHex(highlight),
        rgbToHex(shoulder),
        rgbToHex(rgb),
        rgbToHex(edge)
    ];

    crystalBandCache.set(
        baseColor,
        bands);

    return bands;
}

function drawLightBorder(
    ctx,
    x,
    y,
    width,
    height,
    theme) {
    ctx.strokeStyle =
        `rgba(255,255,255,${theme.cellBorderOpacity})`;

    ctx.lineWidth =
        Math.max(
            1,
            Math.min(
                4,
                Math.min(width, height) * 0.025));

    const inset =
        Math.max(
            2,
            Math.min(width, height) * 0.035);

    ctx.strokeRect(
        x + inset,
        y + inset,
        width - inset * 2,
        height - inset * 2);
}

function drawGrid(
    ctx,
    rows,
    columns,
    cellWidth,
    cellHeight,
    theme) {
    const width =
        columns * cellWidth;

    const height =
        rows * cellHeight;

    ctx.save();

    ctx.strokeStyle = theme.gridLineColor;
    ctx.lineWidth = 1;

    /*
     * 将外边框向内缩半个像素，
     * 避免线条落在 Canvas 边界上被裁剪。
     */
    const left = 0.5;
    const top = 0.5;
    const right = Math.max(
        left,
        width - 0.5);

    const bottom = Math.max(
        top,
        height - 0.5);

    for (let column = 0;
        column <= columns;
        column++) {
        const x =
            column === columns
                ? right
                : column * cellWidth;

        ctx.beginPath();
        ctx.moveTo(x, top);
        ctx.lineTo(x, bottom);
        ctx.stroke();
    }

    for (let row = 0;
        row <= rows;
        row++) {
        const y =
            row === rows
                ? bottom
                : row * cellHeight;

        ctx.beginPath();
        ctx.moveTo(left, y);
        ctx.lineTo(right, y);
        ctx.stroke();
    }

    ctx.restore();
}

const FALLBACK_THEME = {
    colors: {
        r: "#FF3864",
        g: "#83FF38",
        b: "#65B7FF",
        c: "#35E6C1",
        m: "#D85CFF",
        y: "#FFB83E",
        w: "#D8D8D8",
        k: "#35353C",
        u: "#A9BAC8"
    },
    cellWidth: 100,
    cellHeight: 76,
    fitMargin: 12,
    maxFitScale: 1.45,
    gridLineColor: "#9E9E9E",
    selectionColor: "#1976D2",
    cellBorderOpacity: 0.72,
    pinBarRatio: 1 / 3,
    exportCellWidth: 128,
    exportCellHeight: 96,
    maxExportSide: 16000
};

/*
 * 主题由 C# 端（ShapeEditor.Core）随每次渲染一起传下来，
 * 正常情况一定存在；FALLBACK_THEME 只用于极端情况下兜底。
 */
function resolveTheme(state) {
    if (state && state.theme) {
        return state.theme;
    }

    return FALLBACK_THEME;
}

function getColor(code, theme) {
    if (theme && theme.colors && theme.colors[code]) {
        return theme.colors[code];
    }

    switch (code) {
        case "r": return "#FF3864";
        case "g": return "#83FF38";
        case "b": return "#65B7FF";
        case "c": return "#35E6C1";
        case "m": return "#D85CFF";
        case "y": return "#FFB83E";
        case "w": return "#D8D8D8";
        case "k": return "#35353C";
        case "u": return "#A9BAC8";
        default: return "#FFFFFF";
    }
}

function hexToRgb(hex) {
    return {
        r: parseInt(hex.substring(1, 3), 16),
        g: parseInt(hex.substring(3, 5), 16),
        b: parseInt(hex.substring(5, 7), 16)
    };
}

function adjustColor(rgb, factor) {
    return {
        r: Math.round(rgb.r * factor),
        g: Math.round(rgb.g * factor),
        b: Math.round(rgb.b * factor)
    };
}

function mixWithWhite(rgb, amount) {
    return {
        r: Math.round(rgb.r + (255 - rgb.r) * amount),
        g: Math.round(rgb.g + (255 - rgb.g) * amount),
        b: Math.round(rgb.b + (255 - rgb.b) * amount)
    };
}

function rgbToHex(rgb) {
    return "#" +
        [rgb.r, rgb.g, rgb.b]
            .map(value =>
                value.toString(16).padStart(2, "0"))
            .join("");
}

function drawSelectedCell(
    ctx,
    state,
    layer,
    part,
    cellWidth,
    cellHeight,
    theme) {
    const visualRow =
        state.rows - 1 - layer;

    const x =
        part * cellWidth;

    const y =
        visualRow * cellHeight;

    const inset =
        Math.max(
            2,
            Math.min(
                cellWidth,
                cellHeight) * 0.035);

    ctx.save();

    ctx.strokeStyle = theme.selectionColor;
    ctx.lineWidth = Math.max(
        2,
        Math.min(
            5,
            Math.min(
                cellWidth,
                cellHeight) * 0.035));

    ctx.strokeRect(
        x + inset,
        y + inset,
        cellWidth - inset * 2,
        cellHeight - inset * 2);

    ctx.restore();
}

function getGestureInfo(first, second) {
    const dx = second.x - first.x;
    const dy = second.y - first.y;

    return {
        distance: Math.sqrt(dx * dx + dy * dy),
        centerX: (first.x + second.x) / 2,
        centerY: (first.y + second.y) / 2
    };
}

function canvasToBlob(canvas) {
    return new Promise(function (resolve, reject) {
        canvas.toBlob(function (blob) {
            if (blob) {
                resolve(blob);
            }
            else {
                reject(new Error("无法生成 PNG 图片。"));
            }
        }, "image/png");
    });
}
/*
 * 合成导出：把若干竖式图按“输入 → 产物”的横向流程拼成一张图。
 *
 * sections: [{ label, states: [ShapeCanvasState], arrowBefore: bool }]
 * 同一 section 内多张图纵向排列（切割的东西两半用得到）。
 */
window.shapeGrid.downloadComposition = async function (sections, fileName) {
    const padding = 28;
    const labelHeight = 30;
    const gap = 14;
    const arrowWidth = 56;
    const maxSide = 16000;

    const rendered = [];

    for (let i = 0; i < sections.length; i++) {
        const section = sections[i];
        const images = [];

        for (let j = 0; j < section.states.length; j++) {
            images.push(createFullImageCanvas(section.states[j]));
        }

        rendered.push({
            label: section.label || "",
            images: images,
            arrowBefore: !!section.arrowBefore
        });
    }

    const widths = rendered.map(function (section) {
        let width = 120;

        for (let i = 0; i < section.images.length; i++) {
            width = Math.max(width, section.images[i].width);
        }

        return width;
    });

    const heights = rendered.map(function (section) {
        let height = 0;

        for (let i = 0; i < section.images.length; i++) {
            height += section.images[i].height;

            if (i < section.images.length - 1) {
                height += gap;
            }
        }

        return height;
    });

    let totalWidth = padding * 2;

    for (let i = 0; i < rendered.length; i++) {
        totalWidth += widths[i];

        if (i > 0 && rendered[i].arrowBefore) {
            totalWidth += arrowWidth;
        }
    }

    const maxHeight = Math.max.apply(null, heights);
    const totalHeight = padding * 2 + labelHeight + maxHeight;

    if (totalWidth > maxSide || totalHeight > maxSide) {
        throw new Error(`图片尺寸过大：${totalWidth} × ${totalHeight}`);
    }

    const canvas = document.createElement("canvas");
    canvas.width = totalWidth;
    canvas.height = totalHeight;

    const ctx = canvas.getContext("2d");

    ctx.fillStyle = "#FFFFFF";
    ctx.fillRect(0, 0, totalWidth, totalHeight);

    ctx.font = '600 16px "Microsoft YaHei", "Noto Sans SC", sans-serif';
    ctx.fillStyle = "#212121";
    ctx.textAlign = "center";
    ctx.textBaseline = "top";

    let x = padding;

    for (let i = 0; i < rendered.length; i++) {
        const section = rendered[i];

        if (i > 0 && section.arrowBefore) {
            ctx.fillText(
                "→",
                x + arrowWidth / 2,
                padding + labelHeight + maxHeight / 2 - 12);

            x += arrowWidth;
        }

        ctx.fillText(section.label, x + widths[i] / 2, padding);

        let y = padding + labelHeight;

        for (let j = 0; j < section.images.length; j++) {
            const image = section.images[j];

            ctx.drawImage(image, x + (widths[i] - image.width) / 2, y);

            y += image.height + gap;
        }

        x += widths[i];
    }

    // 箭头单独一遍绘制，避免被后绘制的节点卡片遮住
    for (let i = 0; i < edges.length; i++) {
        const edge = edges[i];
        const from = byId[edge.from];
        const to = byId[edge.to];

        if (!from || !to) { continue; }

        const a1 = edgeAnchor(from, to);
        const a2 = edgeAnchor(to, from);

        let vx = a2.x - a1.x;
        let vy = a2.y - a1.y;
        const len = Math.max(1, Math.sqrt(vx * vx + vy * vy));

        vx /= len;
        vy /= len;

        const tipX = (edgeGeom[i] ? edgeGeom[i].x : a2.x) - vx * 3;
        const tipY = (edgeGeom[i] ? edgeGeom[i].y : a2.y) - vy * 3;

        const head = 11;
        const half = 5;
        const bx = tipX - vx * head;
        const by = tipY - vy * head;

        ctx.beginPath();
        ctx.moveTo(tipX, tipY);
        ctx.lineTo(bx - vy * half, by + vx * half);
        ctx.lineTo(bx + vy * half, by - vx * half);
        ctx.closePath();
        ctx.fillStyle = "#512BD4";
        ctx.fill();
    }
    const blob = await canvasToBlob(canvas);
    if (await window.shapeGridTryShare(blob, fileName)) { return; }
    const url = URL.createObjectURL(blob);

    const link = document.createElement("a");
    link.href = url;
    link.download = fileName;
    link.style.display = "none";

    document.body.appendChild(link);
    window.shapeGridSaveOrShare(link, fileName);
    link.remove();

    URL.revokeObjectURL(url);
};
/*
 * 合成导出（布局版）：左侧一列输入，箭头，右侧一列产物。
 * 堆叠：左侧上=上方图形、下=下方图形；右侧=产物（垂直居中）。
 * 切割：左侧=原图形；右侧=西半(上)、东半(下)。
 */
window.shapeGrid.downloadComposition = async function (sections, fileName, operation) {
    const padding = 28;
    const titleHeight = 44;
    const labelHeight = 26;
    const gap = 16;
    const arrowWidth = 64;
    const maxSide = 16000;

    const titles = {
        stack: "堆叠",
        cut: "切割",
        pin: "顶针",
        collapse: "下落"
    };

    if (!sections || sections.length < 2) {
        return;
    }

    function toImage(section) {
        return createFullImageCanvas(section.states[0]);
    }

    function build(section, label) {
        return { label: label, image: toImage(section) };
    }

    let left = [];
    let right = [];

    if (operation === "stack" && sections.length >= 3) {
        // 左侧从上到下：上方、下方
        left = [build(sections[1], "上方图形"), build(sections[0], "下方图形")];
        right = [build(sections[2], "堆叠产物")];
    }
    else if (operation === "cut" && sections.length === 2) {
        left = [build(sections[0], "原图形")];

        const states = sections[1].states;
        right = [
            { label: "西半", image: createFullImageCanvas(states[0]) },
            { label: "东半", image: createFullImageCanvas(states[1]) }
        ];
    }
    else {
        left = [build(sections[0], "原图形")];
        right = [build(sections[1], sections[1].label || "产物")];
    }

    function columnWidth(items) {
        let width = 120;

        for (let i = 0; i < items.length; i++) {
            width = Math.max(width, items[i].image.width);
        }

        return width;
    }

    function columnHeight(items) {
        let height = 0;

        for (let i = 0; i < items.length; i++) {
            height += items[i].image.height + labelHeight;

            if (i < items.length - 1) {
                height += gap;
            }
        }

        return height;
    }

    const leftWidth = columnWidth(left);
    const rightWidth = columnWidth(right);
    const leftHeight = columnHeight(left);
    const rightHeight = columnHeight(right);

    const contentHeight = Math.max(leftHeight, rightHeight);
    const totalWidth = padding * 2 + leftWidth + arrowWidth + rightWidth;
    const totalHeight = padding * 2 + titleHeight + contentHeight;

    if (totalWidth > maxSide || totalHeight > maxSide) {
        throw new Error("图片尺寸过大：" + totalWidth + " × " + totalHeight);
    }

    const canvas = document.createElement("canvas");
    canvas.width = totalWidth;
    canvas.height = totalHeight;

    const ctx = canvas.getContext("2d");

    ctx.fillStyle = "#FFFFFF";
    ctx.fillRect(0, 0, totalWidth, totalHeight);

    ctx.fillStyle = "#212121";
    ctx.textAlign = "center";
    ctx.textBaseline = "top";

    ctx.font = '700 22px "Microsoft YaHei", "Noto Sans SC", sans-serif';
    ctx.fillText(titles[operation] || "", totalWidth / 2, padding);

    function drawColumn(items, x, columnH) {
        let y = padding + titleHeight + (contentHeight - columnH) / 2;

        for (let i = 0; i < items.length; i++) {
            const item = items[i];

            ctx.font = '400 14px "Microsoft YaHei", "Noto Sans SC", sans-serif';
            ctx.fillStyle = "#6B6B76";
            ctx.fillText(item.label, x + leftWidthOr(item), y);

            ctx.drawImage(
                item.image,
                x + (columnWidth(items) - item.image.width) / 2,
                y + labelHeight);

            y += item.image.height + labelHeight + gap;
        }
    }

    function leftWidthOr(item) {
        return 0;
    }

    // 左列
    let yLeft = padding + titleHeight + (contentHeight - leftHeight) / 2;

    for (let i = 0; i < left.length; i++) {
        const item = left[i];

        ctx.font = '400 14px "Microsoft YaHei", "Noto Sans SC", sans-serif';
        ctx.fillStyle = "#6B6B76";
        ctx.fillText(item.label, padding + leftWidth / 2, yLeft);

        ctx.drawImage(
            item.image,
            padding + (leftWidth - item.image.width) / 2,
            yLeft + labelHeight);

        yLeft += item.image.height + labelHeight + gap;
    }

    // 箭头
    const arrowX = padding + leftWidth + arrowWidth / 2;
    const arrowY = padding + titleHeight + contentHeight / 2;

    ctx.font = '700 34px "Microsoft YaHei", sans-serif';
    ctx.fillStyle = "#512BD4";
    ctx.fillText("→", arrowX, arrowY - 22);

    // 右列
    const rightX = padding + leftWidth + arrowWidth;
    let yRight = padding + titleHeight + (contentHeight - rightHeight) / 2;

    for (let i = 0; i < right.length; i++) {
        const item = right[i];

        ctx.font = '400 14px "Microsoft YaHei", "Noto Sans SC", sans-serif';
        ctx.fillStyle = "#6B6B76";
        ctx.fillText(item.label, rightX + rightWidth / 2, yRight);

        ctx.drawImage(
            item.image,
            rightX + (rightWidth - item.image.width) / 2,
            yRight + labelHeight);

        yRight += item.image.height + labelHeight + gap;
    }

    // 箭头单独一遍绘制，避免被后绘制的节点卡片遮住
    for (let i = 0; i < edges.length; i++) {
        const edge = edges[i];
        const from = byId[edge.from];
        const to = byId[edge.to];

        if (!from || !to) { continue; }

        const a1 = edgeAnchor(from, to);
        const a2 = edgeAnchor(to, from);

        let vx = a2.x - a1.x;
        let vy = a2.y - a1.y;
        const len = Math.max(1, Math.sqrt(vx * vx + vy * vy));

        vx /= len;
        vy /= len;

        const tipX = (edgeGeom[i] ? edgeGeom[i].x : a2.x) - vx * 3;
        const tipY = (edgeGeom[i] ? edgeGeom[i].y : a2.y) - vy * 3;

        const head = 11;
        const half = 5;
        const bx = tipX - vx * head;
        const by = tipY - vy * head;

        ctx.beginPath();
        ctx.moveTo(tipX, tipY);
        ctx.lineTo(bx - vy * half, by + vx * half);
        ctx.lineTo(bx + vy * half, by - vx * half);
        ctx.closePath();
        ctx.fillStyle = "#512BD4";
        ctx.fill();
    }
    const blob = await canvasToBlob(canvas);
    if (await window.shapeGridTryShare(blob, fileName)) { return; }
    const url = URL.createObjectURL(blob);

    const link = document.createElement("a");
    link.href = url;
    link.download = fileName;
    link.style.display = "none";

    document.body.appendChild(link);
    window.shapeGridSaveOrShare(link, fileName);
    link.remove();

    URL.revokeObjectURL(url);
};
/*
 * 路径图导出：按节点 row/col 重绘整张制作路径。
 * 主数据流用实线 + 操作标签；引用关系用虚线 + #编号（远距离只标编号）。
 */
window.shapeGrid.downloadGraph = async function (payload, fileName) {
    const CELL_W = 250;
    const CELL_H = 400;
    const NODE_W = 210;
    const NODE_H = 280;
    const PAD = 24;
    const maxSide = 16000;

    const nodes = payload.nodes || [];
    const edges = payload.edges || [];

    if (nodes.length === 0) {
        return;
    }

    const byId = {};

    let maxCol = 0;
    let maxRow = 0;

    for (let i = 0; i < nodes.length; i++) {
        const node = nodes[i];

        byId[node.id] = node;
        maxCol = Math.max(maxCol, node.col);
        maxRow = Math.max(maxRow, node.row);
    }

    const width = PAD * 2 + (maxCol + 1) * CELL_W + (NODE_W - CELL_W);
    const height = PAD * 2 + (maxRow + 1) * CELL_H + (NODE_H - CELL_H);

    if (width > maxSide || height > maxSide) {
        throw new Error("图片尺寸过大：" + width + " × " + height);
    }

    const canvas = document.createElement("canvas");
    canvas.width = width;
    canvas.height = height;

    const ctx = canvas.getContext("2d");

    const exportScale = 1;

    if (width * exportScale > 16000 || height * exportScale > 16000) {
        throw new Error("图片过大：" + Math.round(width * exportScale) + " × " +
            Math.round(height * exportScale) + " 像素，请减少节点数量后重试。");
    }

    canvas.width = Math.round(width * exportScale);
    canvas.height = Math.round(height * exportScale);

    ctx.scale(exportScale, exportScale);
    ctx.fillStyle = "#FFFFFF";
    ctx.fillRect(0, 0, width, height);

function edgeAnchor(node, other) {
        const cx = nodeLeft(node) + (node._w || NODE_W) / 2;
        const cy = nodeTop(node) + (node._height || NODE_H) / 2;

        const ox = nodeLeft(other) + (other._w || NODE_W) / 2;
        const oy = nodeTop(other) + (other._height || NODE_H) / 2;

        let dx = ox - cx;
        let dy = oy - cy;
        const len = Math.sqrt(dx * dx + dy * dy);

        if (len < 1) {
            return { x: cx, y: cy + (node._height || NODE_H) / 2 };
        }

        dx /= len;
        dy /= len;

        const hw = (node._w || NODE_W) / 2;
        const hh = (node._height || NODE_H) / 2;

        const sx = Math.abs(dx) < 1e-6 ? Number.MAX_VALUE : hw / Math.abs(dx);
        const sy = Math.abs(dy) < 1e-6 ? Number.MAX_VALUE : hh / Math.abs(dy);

        const scale = Math.min(sx, sy);

        return { x: cx + dx * scale, y: cy + dy * scale };
    }

    function nodeLeft(node) { return PAD + node.col * CELL_W; }
    function nodeTop(node) { return PAD + node.row * CELL_H; }

    const edgeGeom = [];

    // ---- 连线 ----
    const outIndex = {};
    const outCount = {};
    const inIndex = {};
    const inCount = {};

    for (let i = 0; i < edges.length; i++) {
        const edge = edges[i];

        outIndex[i] = (outCount[edge.from] || 0);
        outCount[edge.from] = (outCount[edge.from] || 0) + 1;
        inIndex[i] = (inCount[edge.to] || 0);
        inCount[edge.to] = (inCount[edge.to] || 0) + 1;
    }

    function spread(index, count, step) {
        if (count <= 1) {
            return 0;
        }

        return Math.round((index - (count - 1) / 2) * step);
    }

    function arrowHeadAt(x1, y1, x2, y2, color) {
        const angle = Math.atan2(y2 - y1, x2 - x1);
        const size = 10;

        ctx.save();
        ctx.translate(x2, y2);
        ctx.rotate(angle);
        ctx.beginPath();
        ctx.moveTo(0, 0);
        ctx.lineTo(-size, -size * 0.55);
        ctx.lineTo(-size, size * 0.55);
        ctx.closePath();
        ctx.fillStyle = color;
        ctx.fill();
        ctx.restore();
    }

    function arrowHead(x, y, dashed) {
        ctx.beginPath();
        ctx.moveTo(x - 5, y - 9);
        ctx.lineTo(x + 5, y - 9);
        ctx.lineTo(x, y);
        ctx.closePath();
        ctx.fillStyle = dashed ? "#8B7BBF" : "#512BD4";
        ctx.fill();
    }

    for (let i = 0; i < edges.length; i++) {
        const edge = edges[i];
        const from = byId[edge.from];
        const to = byId[edge.to];

        if (!from || !to) {
            continue;
        }

        if (edge.kind === "ref") {
            const far = Math.abs(from.row - to.row) > 2 || Math.abs(from.col - to.col) > 2;

            if (far) {
                // 远距离引用只标编号，不画长线
                ctx.font = '600 12px "Microsoft YaHei", sans-serif';
                ctx.fillStyle = "#8B7BBF";
                ctx.textAlign = "right";
                ctx.textBaseline = "top";
                ctx.fillText(edge.label, nodeLeft(to) + NODE_W - 6, nodeTop(to) + 6);

                continue;
            }

            const x1 = nodeLeft(from) + NODE_W / 2;
            const y1 = nodeTop(from) + NODE_H;
            const x2 = nodeLeft(to) + NODE_W / 2;

            ctx.save();
            ctx.setLineDash([6, 5]);
            ctx.strokeStyle = "#8B7BBF";
            ctx.lineWidth = 1.6;
            ctx.beginPath();
            ctx.moveTo(x1, y1);
            ctx.lineTo(x1, y1 + 24);
            ctx.lineTo(x2, y1 + 24);
            ctx.lineTo(x2, nodeTop(to) - 6);
            ctx.stroke();
            ctx.restore();

            arrowHead(x2, nodeTop(to), true);

            continue;
        }

        const x1 = nodeLeft(from) + NODE_W / 2 + spread(outIndex[i], outCount[edge.from], 30);
        const x2 = nodeLeft(to) + NODE_W / 2 + spread(inIndex[i], inCount[edge.to], 30);

        const y1 = nodeTop(from) + NODE_H;
        const y2 = nodeTop(to);

        ctx.strokeStyle = "#512BD4";
        ctx.lineWidth = 2;
        ctx.beginPath();
        ctx.moveTo(x1, y1);
        ctx.lineTo(x2, y2);
        ctx.stroke();

        arrowHeadAt(x1, y1, x2, y2, "#512BD4");

        const t = Math.min(0.9, Math.max(0.1, edge.labelT === undefined ? 0.5 : edge.labelT));
        const dx = x2 - x1;
        const dy = y2 - y1;
        const length = Math.max(1, Math.sqrt(dx * dx + dy * dy));

        let nx = -dy / length;
        let ny = dx / length;

        if (ny > 0) {
            nx = -nx;
            ny = -ny;
        }

        if (Math.abs(dx) < 8) {
            nx = 1;
            ny = 0;
        }

        const offset = Math.abs(dx) < 8 ? 42 : 18;

        const midX = x1 + dx * t + nx * offset;
        const midY = y1 + dy * t + ny * offset;

        // 标签加白底，避免压线
        if (!edge.label) { continue; }
        ctx.font = '400 12px "Microsoft YaHei", sans-serif';
        ctx.textAlign = "center";
        ctx.textBaseline = "middle";

        const labelX = midX;
        const textWidth = ctx.measureText(edge.label).width;

        ctx.fillStyle = "#FFFFFF";
        ctx.fillRect(labelX - textWidth / 2 - 6, midY - 9, textWidth + 12, 18);

        ctx.fillStyle = "#4527A0";
        ctx.fillText(edge.label, labelX, midY);
    }

    // ---- 节点 ----
    for (let i = 0; i < nodes.length; i++) {
        const node = nodes[i];

        const x = nodeLeft(node);
        const y = nodeTop(node);

        ctx.fillStyle = node.isResult ? "#FAF8FF" : "#FFFFFF";
        ctx.strokeStyle = node.isResult ? "#512BD4" : (node.isRef ? "#B9A9EE" : "#D0D0D0");
        ctx.lineWidth = node.isResult ? 2 : 1.2;

        ctx.beginPath();
        ctx.roundRect(x, y, NODE_W, NODE_H, 12);
        ctx.fill();
        ctx.stroke();

        // 标题
        ctx.font = '600 12px "Microsoft YaHei", sans-serif';
        ctx.textAlign = "left";
        ctx.textBaseline = "top";
        ctx.fillStyle = "#6B6B76";
        ctx.fillText("#" + node.seq + " · " + node.label, x + 10, y + 10);

        if (node.refText) {
            ctx.font = '600 12px "Microsoft YaHei", sans-serif';
            ctx.fillStyle = "#8B7BBF";
            ctx.fillText(node.refText, x + 10, y + 26);
        }

        // 缩略图
        if (node.state) {
            const image = createFullImageCanvas(node.state);

            const boxX = x + 10;
            const boxY = y + 40;
            const boxW = NODE_W - 20;
            const boxH = 120;

            const scale = Math.min(boxW / image.width, boxH / image.height);
            const drawW = image.width * scale;
            const drawH = image.height * scale;

            ctx.drawImage(
                image,
                boxX + (boxW - drawW) / 2,
                boxY + (boxH - drawH) / 2,
                drawW,
                drawH);
        }
    }

    // 箭头单独一遍绘制，避免被后绘制的节点卡片遮住
    for (let i = 0; i < edges.length; i++) {
        const edge = edges[i];
        const from = byId[edge.from];
        const to = byId[edge.to];

        if (!from || !to) { continue; }

        const a1 = edgeAnchor(from, to);
        const a2 = edgeAnchor(to, from);

        let vx = a2.x - a1.x;
        let vy = a2.y - a1.y;
        const len = Math.max(1, Math.sqrt(vx * vx + vy * vy));

        vx /= len;
        vy /= len;

        const tipX = (edgeGeom[i] ? edgeGeom[i].x : a2.x) - vx * 3;
        const tipY = (edgeGeom[i] ? edgeGeom[i].y : a2.y) - vy * 3;

        const head = 11;
        const half = 5;
        const bx = tipX - vx * head;
        const by = tipY - vy * head;

        ctx.beginPath();
        ctx.moveTo(tipX, tipY);
        ctx.lineTo(bx - vy * half, by + vx * half);
        ctx.lineTo(bx + vy * half, by - vx * half);
        ctx.closePath();
        ctx.fillStyle = "#512BD4";
        ctx.fill();
    }
    const blob = await canvasToBlob(canvas);
    if (await window.shapeGridTryShare(blob, fileName)) { return; }
    const url = URL.createObjectURL(blob);

    const link = document.createElement("a");
    link.href = url;
    link.download = fileName;
    link.style.display = "none";

    document.body.appendChild(link);
    window.shapeGridSaveOrShare(link, fileName);
    link.remove();

    URL.revokeObjectURL(url);
};
/*
 * 路径图导出（自适应版）：节点高度按图形比例收紧，
 * 每行高度由该行最高节点决定，行间距固定。
 * 覆盖前面的 downloadGraph 实现。
 */
window.shapeGrid.downloadGraph = async function (payload, fileName) {
    const COL_W = 250;
    const NODE_W = 210;
    const PAD = 24;
    const GAP_Y = 90;
    const HEADER_H = 46;
    const MAX_IMAGE_W = NODE_W - 24;
    const MAX_IMAGE_H = 170;
    const maxSide = 16000;

    const nodes = payload.nodes || [];
    const edges = payload.edges || [];

    if (nodes.length === 0) {
        return;
    }

    const byId = {};

    let maxCol = 0;
    let maxRow = 0;

    for (let i = 0; i < nodes.length; i++) {
        const node = nodes[i];

        byId[node.id] = node;
        maxCol = Math.max(maxCol, node.col);
        maxRow = Math.max(maxRow, node.row);

        if (node.state) {
            const image = createFullImageCanvas(node.state);

            const scale = Math.min(
                MAX_IMAGE_W / image.width,
                MAX_IMAGE_H / image.height,
                1);

            node._image = image;
            node._imageW = Math.max(24, Math.round(image.width * scale));
            node._imageH = Math.max(24, Math.round(image.height * scale));
        }
        else {
            node._image = null;
            node._imageW = 0;
            node._imageH = 0;
        }

        node._height = node._image
            ? HEADER_H + node._imageH + 14
            : 120;
    }

    // 行高 = 该行最高节点
        // 与界面一致：节点高度按层数计算（最多 20 行）
    for (const item of nodes) {
        const layerCount = item.state && item.state.rows ? item.state.rows : 6;
        item._height = 50 + layerCount * 30;
        item._w = 16 + (item.state && item.state.columns ? item.state.columns : 12) * 30;
        if (item._image) {
            const availH = Math.max(20, item._height - 44 - 8);
            const fit = Math.min((NODE_W - 24) / item._image.width, availH / item._image.height, 1);

            item._imageW = Math.round(item._image.width * fit);
            item._imageH = Math.round(item._image.height * fit);
        }
    }
const rowHeights = [];

    for (let row = 0; row <= maxRow; row++) {
        let height = 120;

        for (let i = 0; i < nodes.length; i++) {
            if (nodes[i].row === row) {
                height = Math.max(height, nodes[i]._height);
            }
        }

        rowHeights[row] = height;
    }

    const rowY = [PAD];

    for (let row = 1; row <= maxRow; row++) {
        rowY[row] = rowY[row - 1] + rowHeights[row - 1] + GAP_Y;
    }

    const bounds = (() => {
        let minX = Infinity, minY = Infinity, maxX = -Infinity, maxY = -Infinity;

        for (const n of nodes) {
            const nx = (n.x !== undefined ? n.x : n.col * COL_W);
            const ny = (n.y !== undefined ? n.y : rowY[n.row]);

            minX = Math.min(minX, nx);
            minY = Math.min(minY, ny);
            maxX = Math.max(maxX, nx + (n._w || NODE_W));
            maxY = Math.max(maxY, ny + (n._height || 220));
        }

        return { minX, minY, maxX, maxY };
    })();
const width = bounds.maxX - bounds.minX + PAD * 2;
    const height = bounds.maxY - bounds.minY + PAD * 2;

    if (width > maxSide || height > maxSide) {
        throw new Error("图片尺寸过大：" + width + " × " + height);
    }

    const canvas = document.createElement("canvas");
    canvas.width = width;
    canvas.height = height;

    const ctx = canvas.getContext("2d");

    const exportScale = 1;

    if (width * exportScale > 16000 || height * exportScale > 16000) {
        throw new Error("图片过大：" + Math.round(width * exportScale) + " × " +
            Math.round(height * exportScale) + " 像素，请减少节点数量后重试。");
    }

    canvas.width = Math.round(width * exportScale);
    canvas.height = Math.round(height * exportScale);

    ctx.scale(exportScale, exportScale);
    ctx.fillStyle = "#FFFFFF";
    ctx.fillRect(0, 0, width, height);

    function rawLeft(node) { return (node.x !== undefined ? node.x : node.col * COL_W); }
    function rawTop(node) { return (node.y !== undefined ? node.y : rowY[node.row]); }
    function nodeLeft(node) { return PAD + rawLeft(node) - bounds.minX; }
    function nodeTop(node) { return PAD + rawTop(node) - bounds.minY; }
    function edgeAnchor(node, other) {
        const cx = nodeLeft(node) + (node._w || NODE_W) / 2;
        const cy = nodeTop(node) + (node._height || 220) / 2;
        const ox = nodeLeft(other) + (other._w || NODE_W) / 2;
        const oy = nodeTop(other) + (other._height || 220) / 2;

        let dx = ox - cx;
        let dy = oy - cy;
        const len = Math.sqrt(dx * dx + dy * dy);

        if (len < 1) {
            return { x: cx, y: cy + (node._height || 220) / 2 };
        }

        dx /= len;
        dy /= len;

        const hw = (node._w || NODE_W) / 2;
        const hh = (node._height || 220) / 2;
        const sx = Math.abs(dx) < 1e-6 ? Number.MAX_VALUE : hw / Math.abs(dx);
        const sy = Math.abs(dy) < 1e-6 ? Number.MAX_VALUE : hh / Math.abs(dy);
        const scale = Math.min(sx, sy);

        return { x: cx + dx * scale, y: cy + dy * scale };
    }

    // 出入边序号，端点错开
    const outIndex = {};
    const outCount = {};
    const inIndex = {};
    const inCount = {};

    for (let i = 0; i < edges.length; i++) {
        const edge = edges[i];

        outIndex[i] = (outCount[edge.from] || 0);
        outCount[edge.from] = (outCount[edge.from] || 0) + 1;
        inIndex[i] = (inCount[edge.to] || 0);
        inCount[edge.to] = (inCount[edge.to] || 0) + 1;
    }

    function spread(index, count, step) {
        if (count <= 1) {
            return 0;
        }

        return Math.round((index - (count - 1) / 2) * step);
    }

    function arrowHeadAt(x1, y1, x2, y2) {
        const angle = Math.atan2(y2 - y1, x2 - x1);
        const size = 10;

        ctx.save();
        ctx.translate(x2, y2);
        ctx.rotate(angle);
        ctx.beginPath();
        ctx.moveTo(0, 0);
        ctx.lineTo(-size, -size * 0.55);
        ctx.lineTo(-size, size * 0.55);
        ctx.closePath();
        ctx.fillStyle = "#512BD4";
        ctx.fill();
        ctx.restore();
    }

    const edgeGeom = [];

    // ---- 连线 ----
    for (let i = 0; i < edges.length; i++) {
        const edge = edges[i];
        const from = byId[edge.from];
        const to = byId[edge.to];

        if (!from || !to) {
            continue;
        }

        // 与界面一致：锚点取连心线与矩形边界交点，多条边沿法线错开
        const a1 = edgeAnchor(from, to);
        const a2 = edgeAnchor(to, from);

        const vx = a2.x - a1.x;
        const vy = a2.y - a1.y;
        const vlen = Math.max(1, Math.sqrt(vx * vx + vy * vy));

        const px = -vy / vlen;
        const py = vx / vlen;

        const o1 = 0;
        const o2 = 0;

        const x1 = a1.x + px * o1;
        const y1 = a1.y + py * o1;
        const x2 = a2.x + px * o2;
        const y2 = a2.y + py * o2;

        edgeGeom[i] = { x: x2, y: y2, nx: px, ny: py };

        ctx.strokeStyle = "#512BD4";
        ctx.lineWidth = 2;
        ctx.beginPath();
        ctx.moveTo(x1, y1);
        ctx.lineTo(x2, y2);
        ctx.stroke();


        const t = Math.min(0.9, Math.max(0.1, edge.labelT === undefined ? 0.5 : edge.labelT));
        const dx = x2 - x1;
        const dy = y2 - y1;
        const length = Math.max(1, Math.sqrt(dx * dx + dy * dy));

        let nx = -dy / length;
        let ny = dx / length;

        if (ny > 0) {
            nx = -nx;
            ny = -ny;
        }

        if (Math.abs(dx) < 8) {
            nx = 1;
            ny = 0;
        }

        const offset = Math.abs(dx) < 8 ? 42 : 18;
        const labelX = x1 + dx * t + nx * offset;
        const labelY = y1 + dy * t + ny * offset;

        if (!edge.label) { continue; }
        ctx.font = '400 12px "Microsoft YaHei", sans-serif';
        ctx.textAlign = "center";
        ctx.textBaseline = "middle";

        const textWidth = ctx.measureText(edge.label).width;

        ctx.fillStyle = "#FFFFFF";
        ctx.fillRect(labelX - textWidth / 2 - 6, labelY - 9, textWidth + 12, 18);

        ctx.fillStyle = "#4527A0";
        ctx.fillText(edge.label, labelX, labelY);
    }

    // ---- 节点 ----
    for (let i = 0; i < nodes.length; i++) {
        const node = nodes[i];

        const x = nodeLeft(node);
        const y = nodeTop(node);
        const h = node._height;

        ctx.fillStyle = node.isResult ? "#FAF8FF" : "#FFFFFF";
        ctx.strokeStyle = node.isResult ? "#512BD4" : (node.isRef ? "#B9A9EE" : "#D0D0D0");
        ctx.lineWidth = node.isResult ? 2 : 1.2;

        ctx.beginPath();
        ctx.roundRect(x, y, node._w || NODE_W, h, 12);
        ctx.fill();
        ctx.stroke();

        ctx.font = '600 12px "Microsoft YaHei", sans-serif';
        ctx.textAlign = "left";
        ctx.textBaseline = "top";
        ctx.fillStyle = "#6B6B76";
        ctx.fillText("#" + node.seq + " · " + node.label, x + 10, y + 10);

        if (node.refText) {
            ctx.font = '600 12px "Microsoft YaHei", sans-serif';
            ctx.fillStyle = "#8B7BBF";
            ctx.fillText(node.refText, x + 10, y + 26);
        }

        // 与界面一致：按节点框实时绘制表格（c/S 字形、顶针黑条 + 底色）
        if (node.state && node.state.cells) {
            const columns = node.state.columns;
            const rows = node.state.rows;
            const cellW = 30;
            const cellH = 30;

            const left = x + ((node._w || NODE_W) - columns * 30) / 2;
            const top = y + HEADER_H;

            for (let row = 0; row < rows; row++) {
                for (let column = 0; column < columns; column++) {
                    const cell = node.state.cells[row * columns + column] || {};
                    const cx = left + column * cellW;
                    const cy = top + row * cellH;

                    if (cell.type && cell.type !== "empty") {
                        if (cell.type === "pin") {
                            // 顶针：白底 + 居中黑条，不画字母。
                            ctx.fillStyle = "#FFFFFF";
                            ctx.fillRect(cx + cellW * 0.08, cy + cellH * 0.08, cellW * 0.84, cellH * 0.84);

                            const barWidth = cellW * 0.84 / 3;

                            ctx.fillStyle = "#000000";
                            ctx.fillRect(
                                cx + (cellW - barWidth) / 2,
                                cy + cellH * 0.08,
                                barWidth,
                                cellH * 0.84);
                        }
                        else {
                            ctx.fillStyle = cell.type === "crystal"
                                ? "#FF2D55"
                                : (cell.colorCode ? "#4A90D9" : "#2B2B2B");

                            ctx.fillRect(cx + cellW * 0.08, cy + cellH * 0.08, cellW * 0.84, cellH * 0.84);

                            if (cellW >= 8 && cellH >= 8) {
                                ctx.fillStyle = "#FFFFFF";
                                ctx.font = '700 ' + Math.round(Math.min(cellW, cellH) * 0.55) + 'px "Microsoft YaHei", sans-serif';
                                ctx.textAlign = "center";
                                ctx.textBaseline = "middle";
                                ctx.fillText(
                                    cellGlyph(cell, node.state.language),
                                    cx + cellW / 2,
                                    cy + cellH / 2);
                            }
                        }
                    }

                    ctx.strokeStyle = "#E6E2F2";
                    ctx.lineWidth = 0.6;
                    ctx.strokeRect(cx, cy, cellW, cellH);
                }
            }

            // 工作区「导出图片」也跟随粘连开关（默认关）。
            drawAdhesion(ctx, node.state, left, top, cellW, cellH);
        }
    }

    // 箭头单独一遍绘制，避免被后绘制的节点卡片遮住
    for (let i = 0; i < edges.length; i++) {
        const edge = edges[i];
        const from = byId[edge.from];
        const to = byId[edge.to];

        if (!from || !to) { continue; }

        const a1 = edgeAnchor(from, to);
        const a2 = edgeAnchor(to, from);

        let vx = a2.x - a1.x;
        let vy = a2.y - a1.y;
        const len = Math.max(1, Math.sqrt(vx * vx + vy * vy));

        vx /= len;
        vy /= len;

        const tipX = (edgeGeom[i] ? edgeGeom[i].x : a2.x) - vx * 3;
        const tipY = (edgeGeom[i] ? edgeGeom[i].y : a2.y) - vy * 3;

        const head = 11;
        const half = 5;
        const bx = tipX - vx * head;
        const by = tipY - vy * head;

        ctx.beginPath();
        ctx.moveTo(tipX, tipY);
        ctx.lineTo(bx - vy * half, by + vx * half);
        ctx.lineTo(bx + vy * half, by - vx * half);
        ctx.closePath();
        ctx.fillStyle = "#512BD4";
        ctx.fill();
    }
    const blob = await canvasToBlob(canvas);
    if (await window.shapeGridTryShare(blob, fileName)) { return; }
    const url = URL.createObjectURL(blob);

    const link = document.createElement("a");
    link.href = url;
    link.download = fileName;
    link.style.display = "none";

    document.body.appendChild(link);
    window.shapeGridSaveOrShare(link, fileName);
    link.remove();

    URL.revokeObjectURL(url);
};
window.shapeUi = {
    focus: function (element) {
        try {
            element.focus();
            element.select();
        } catch (e) {
        }
    }
};
/*
 * 移动端优先调起系统分享（保存到相册/发送给应用），
 * 不支持 Web Share 时才退回浏览器下载。
 */
window.shapeGridSaveOrShare = async function (link, fileName) {
    try {
        if (navigator.canShare &&
            link.href &&
            link.href.indexOf("blob:") === 0) {
            const response = await fetch(link.href);
            const blob = await response.blob();
            const file = new File([blob], fileName, {
                type: blob.type || "image/png"
            });

            if (navigator.canShare({ files: [file] })) {
                await navigator.share({ files: [file], title: fileName });

                URL.revokeObjectURL(link.href);
                link.remove();

                return;
            }
        }
    } catch (error) {
        /* 用户取消分享或环境不支持，继续走下载 */
    }

    link.click();
};
/*
 * 直接拿现有 blob 调系统分享：不再 fetch，避免丢失用户手势
 * 导致 navigator.share 抛 NotAllowedError 后回落成下载。
 */
window.shapeGridTryShare = async function (blob, fileName) {
    try {
        if (!navigator.canShare || !blob) {
            return false;
        }

        const file = new File([blob], fileName, {
            type: blob.type || "image/png"
        });

        if (!navigator.canShare({ files: [file] })) {
            return false;
        }

        await navigator.share({ files: [file], title: fileName });

        return true;
    } catch (error) {
        return false;
    }
};
/*
 * 分析图导出（单栏版式）。
 *
 * payload 结构见 Models/AnalysisExportPayload.cs：
 * { title, code, state, sections: [{ title, lines, table, axisBlocks, isPlaceholder }], meta, generatedAt }
 * section.table = { headers: [...], rows: [[...], ...], rowStyles: [...] } 时按等宽列表格绘制；
 * section.axisBlocks = [{ title, items: [{ text, isLegal }] }] 时按「一轴一块」绘制：
 * 每个轴一张卡片，块内方向文本自动换行，颜色直接由 isLegal 决定（绿 / 红），
 * 不经过表格行样式，从根上避免行样式与行数错位导致颜色丢失。
 * 否则（或同时还有 lines 时先画文本行）沿用文本行绘制。
 * 页面只会把当前显示的板块放进 sections，隐藏的板块不会出现在图片里。
 */
window.shapeGrid.downloadAnalysis = async function (payload, fileName) {
    const PADDING = 32;
    const TOP_BAR = 6;
    const SECTION_GAP = 22;
    const SECTION_TITLE_HEIGHT = 30;
    const LINE_HEIGHT = 22;
    const MAX_SHAPE_WIDTH = 760;
    const MIN_CONTENT_WIDTH = 720;
    const MAX_SIDE = 16000;

    const TITLE_FONT = '700 30px "Microsoft YaHei", "Noto Sans SC", sans-serif';
    const CODE_FONT = '400 13px Consolas, "Courier New", monospace';
    const SECTION_FONT = '700 18px "Microsoft YaHei", "Noto Sans SC", sans-serif';
    const TEXT_FONT = '400 14px "Microsoft YaHei", "Noto Sans SC", sans-serif';
    const NOTE_FONT = '400 12px "Microsoft YaHei", "Noto Sans SC", sans-serif';
    const NOTE_LINE_HEIGHT = 18;
    const FOOTER_FONT = '400 12px "Microsoft YaHei", "Noto Sans SC", sans-serif';

    const data = payload || {};
    const state = data.state || null;

    // 竖式图尺寸：按列数缩放到最大宽度，避免宽图形把单栏版面撑爆。
    const shapeTheme = resolveTheme(state);
    const baseCellWidth = shapeTheme.exportCellWidth || 128;
    const baseCellHeight = shapeTheme.exportCellHeight || 96;
    const hasShape = !!state && state.columns > 0 && state.rows > 0;
    const shapeScale = hasShape
        ? Math.min(1, MAX_SHAPE_WIDTH / (state.columns * baseCellWidth))
        : 1;
    const cellWidth = baseCellWidth * shapeScale;
    const cellHeight = baseCellHeight * shapeScale;
    const shapeWidth = hasShape ? state.columns * cellWidth : 0;
    const shapeHeight = hasShape ? state.rows * cellHeight : 0;

    const sections = Array.isArray(data.sections) ? data.sections : [];

    // 制作路径节点图按实际尺寸整张绘制；这里先把整张导出图撑到节点图宽度。
    let graphContentWidth = 0;

    for (let i = 0; i < sections.length; i++) {
        const graph = sections[i] && sections[i].graph;

        if (graph) {
            graphContentWidth = Math.max(
                graphContentWidth,
                Number(graph.width) || 0);
        }

        // 角的工序：每条列节点链单独成图，卡片左右还各有 12px 内边距。
        const angleColumns = sections[i] && Array.isArray(sections[i].angleColumns)
            ? sections[i].angleColumns
            : [];

        for (let j = 0; j < angleColumns.length; j++) {
            const angleGraph = angleColumns[j] && angleColumns[j].graph;

            if (angleGraph) {
                graphContentWidth = Math.max(
                    graphContentWidth,
                    (Number(angleGraph.width) || 0) +
                    ANALYSIS_ANGLE_CARD_PADDING * 2);
            }

            // 半边工序的节点链单独成图，同样要把整张导出图撑到它的宽度。
            const halfGraph = angleColumns[j] && angleColumns[j].halfGraph;

            if (halfGraph) {
                graphContentWidth = Math.max(
                    graphContentWidth,
                    (Number(halfGraph.width) || 0) +
                    ANALYSIS_ANGLE_CARD_PADDING * 2);
            }
        }

        /*
         * 三层工序卡片：输出 / 输入 / 步骤都是 30px 单元格的 1:1 竖式图，
         * 卡片左右各有内边距。大图形需要把整张导出图撑宽。
         */
        graphContentWidth = Math.max(
            graphContentWidth,
            workOrderCardsContentWidth(sections[i] && sections[i].workOrderLayers));
    }

    const contentWidth = Math.max(
        MIN_CONTENT_WIDTH,
        shapeWidth,
        graphContentWidth);

    // 先用离屏画布量文本，排版高度确定后再创建正式画布。
    const measureCanvas = document.createElement("canvas");
    const measure = measureCanvas.getContext("2d");

    if (!measure) {
        throw new Error("无法创建画布。");
    }

    const titleLines = wrapAnalysisText(
        measure,
        data.title || "图形分析",
        TITLE_FONT,
        contentWidth,
        false);

    const codeLines = data.code
        ? wrapAnalysisText(measure, data.code, CODE_FONT, contentWidth, true)
        : [];

    const headerHeight =
        titleLines.length * 40 +
        (codeLines.length > 0 ? codeLines.length * 19 + 6 : 0) +
        20;

    const blocks = [
        {
            kind: "header",
            height: headerHeight,
            titleLines: titleLines,
            codeLines: codeLines
        }
    ];

    if (hasShape) {
        blocks.push({
            kind: "shape",
            height: shapeHeight + 26
        });
    }

    for (let i = 0; i < sections.length; i++) {
        const section = sections[i] || {};
        const title = String(section.title || "");

        if (section.isPlaceholder) {
            const text = Array.isArray(section.lines) && section.lines.length > 0
                ? String(section.lines[0])
                : "制作路径（待接入）";

            blocks.push({
                kind: "placeholder",
                height: SECTION_TITLE_HEIGHT + 64 + SECTION_GAP,
                title: title,
                text: text
            });

            continue;
        }

        const lines = [];
        const rawLines = Array.isArray(section.lines) ? section.lines : [];

        for (let j = 0; j < rawLines.length; j++) {
            const wrapped = wrapAnalysisText(
                measure,
                rawLines[j],
                TEXT_FONT,
                contentWidth,
                false);

            for (let k = 0; k < wrapped.length; k++) {
                lines.push(wrapped[k]);
            }
        }

        /*
         * 补充说明用小字号画在正文之后，目前只用于制作路径「未覆盖」的
         * 「这并不代表不可制作」。没有 notes 的板块行为完全不变。
         */
        const noteLines = [];
        const rawNotes = Array.isArray(section.notes) ? section.notes : [];

        for (let j = 0; j < rawNotes.length; j++) {
            const wrapped = wrapAnalysisText(
                measure,
                rawNotes[j],
                NOTE_FONT,
                contentWidth,
                false);

            for (let k = 0; k < wrapped.length; k++) {
                noteLines.push(wrapped[k]);
            }
        }

        // 制作路径节点图：标题与说明行照常绘制，下面按实际尺寸整张画图。
        if (section.graph) {
            blocks.push({
                kind: "graph",
                height:
                    SECTION_TITLE_HEIGHT +
                    lines.length * LINE_HEIGHT +
                    (Number(section.graph.height) || 0) +
                    SECTION_GAP,
                title: title,
                lines: lines,
                graph: section.graph
            });

            continue;
        }

        /*
         * 角的工序：每列一张卡片，卡片内可以是一条步骤节点链。
         * 布局阶段把标题、说明、节点链高度一起量好，绘制阶段直接复用。
         */
        const angleLayout = layoutAnalysisAngleColumns(
            measure,
            section.angleColumns,
            contentWidth);

        if (angleLayout) {
            blocks.push({
                kind: "angleColumns",
                height:
                    SECTION_TITLE_HEIGHT +
                    lines.length * LINE_HEIGHT +
                    noteLines.length * NOTE_LINE_HEIGHT +
                    angleLayout.height +
                    SECTION_GAP,
                title: title,
                lines: lines,
                notes: noteLines,
                angleLayout: angleLayout
            });

            continue;
        }

        /*
         * 三层工序卡片：层标题 + 卡片（标题 / 输入 / 可见步骤 / 输出）。
         * 布局阶段量好全部高度，绘制阶段直接复用，避免卡片高度与内容错位。
         */
        const workOrderLayout = layoutAnalysisWorkOrderLayers(
            measure,
            section.workOrderLayers,
            contentWidth);

        if (workOrderLayout) {
            blocks.push({
                kind: "workOrderCards",
                height:
                    SECTION_TITLE_HEIGHT +
                    lines.length * LINE_HEIGHT +
                    noteLines.length * NOTE_LINE_HEIGHT +
                    workOrderLayout.height +
                    SECTION_GAP,
                title: title,
                lines: lines,
                notes: noteLines,
                workOrderLayout: workOrderLayout
            });

            continue;
        }

        const table = normalizeAnalysisTable(section.table);

        if (table) {
            // 先画 lines（汇总/说明），再画表格；表格高度按行数算，文本宽度在绘制时截断。
            blocks.push({
                kind: "table",
                height:
                    SECTION_TITLE_HEIGHT +
                    lines.length * LINE_HEIGHT +
                    analysisTableHeight(table) +
                    SECTION_GAP,
                title: title,
                lines: lines,
                table: table
            });

            continue;
        }

        // 轴块：每个轴一张卡片，块内方向文本自动换行；导出始终列全部方向。
        const axisBlocks = layoutAnalysisAxisBlocks(measure, section.axisBlocks, contentWidth);

        if (axisBlocks) {
            blocks.push({
                kind: "axisBlocks",
                height:
                    SECTION_TITLE_HEIGHT +
                    lines.length * LINE_HEIGHT +
                    axisBlocks.height +
                    SECTION_GAP,
                title: title,
                lines: lines,
                axisBlocks: axisBlocks
            });

            continue;
        }

        if (lines.length === 0) {
            lines.push("—");
        }

        blocks.push({
            kind: "text",
            height:
                SECTION_TITLE_HEIGHT +
                lines.length * LINE_HEIGHT +
                noteLines.length * NOTE_LINE_HEIGHT +
                SECTION_GAP,
            title: title,
            lines: lines,
            notes: noteLines
        });
    }

    // 底部：分隔线 + 层数/象限数 + 生成时间。
    blocks.push({
        kind: "footer",
        height: 55
    });

    let contentHeight = 0;

    for (let i = 0; i < blocks.length; i++) {
        contentHeight += blocks[i].height;
    }

    const width = contentWidth + PADDING * 2;
    const height = TOP_BAR + PADDING * 2 + contentHeight;

    if (width > MAX_SIDE || height > MAX_SIDE) {
        throw new Error("图片尺寸过大：" + width + " × " + height);
    }

    const canvas = document.createElement("canvas");
    canvas.width = width;
    canvas.height = height;

    const ctx = canvas.getContext("2d");

    if (!ctx) {
        throw new Error("无法创建画布。");
    }

    ctx.fillStyle = "#FFFFFF";
    ctx.fillRect(0, 0, width, height);

    // 顶部主色装饰条，与站点的 #512bd4 主色一致。
    ctx.fillStyle = "#512BD4";
    ctx.fillRect(0, 0, width, TOP_BAR);

    let y = TOP_BAR + PADDING;

    function drawSectionTitle(title, top) {
        ctx.fillStyle = "#512BD4";
        ctx.fillRect(PADDING, top + 5, 4, 18);

        ctx.font = SECTION_FONT;
        ctx.fillStyle = "#222222";
        ctx.textAlign = "left";
        ctx.textBaseline = "top";
        ctx.fillText(title, PADDING + 12, top + 3);
    }

    for (let i = 0; i < blocks.length; i++) {
        const block = blocks[i];

        if (block.kind === "header") {
            ctx.textAlign = "center";
            ctx.textBaseline = "top";

            ctx.font = TITLE_FONT;
            ctx.fillStyle = "#222222";

            for (let j = 0; j < block.titleLines.length; j++) {
                ctx.fillText(block.titleLines[j], width / 2, y);
                y += 40;
            }

            if (block.codeLines.length > 0) {
                y += 6;

                ctx.font = CODE_FONT;
                ctx.fillStyle = "#4527A0";

                for (let j = 0; j < block.codeLines.length; j++) {
                    ctx.fillText(block.codeLines[j], width / 2, y);
                    y += 19;
                }
            }

            y += 20;
            continue;
        }

        if (block.kind === "shape") {
            const shapeLeft = PADDING + (contentWidth - shapeWidth) / 2;

            ctx.strokeStyle = "#E6E2F2";
            ctx.lineWidth = 1;
            ctx.strokeRect(shapeLeft - 1, y - 1, shapeWidth + 2, shapeHeight + 2);

            window.shapeGrid.drawAnalysisShape(
                ctx,
                state,
                shapeLeft,
                y,
                cellWidth,
                cellHeight);

            y += block.height;
            continue;
        }

        if (block.kind === "text") {
            drawSectionTitle(block.title, y);

            ctx.font = TEXT_FONT;
            ctx.fillStyle = "#3A3A44";
            ctx.textAlign = "left";
            ctx.textBaseline = "top";

            let lineY = y + SECTION_TITLE_HEIGHT;

            for (let j = 0; j < block.lines.length; j++) {
                if (block.lines[j] !== "") {
                    ctx.fillText(block.lines[j], PADDING, lineY);
                }

                lineY += LINE_HEIGHT;
            }

            // 补充说明：更小的字号与更浅的颜色，跟在正文之后
            const noteLines = Array.isArray(block.notes) ? block.notes : [];

            if (noteLines.length > 0) {
                ctx.font = NOTE_FONT;
                ctx.fillStyle = "#6B6B76";

                for (let j = 0; j < noteLines.length; j++) {
                    if (noteLines[j] !== "") {
                        ctx.fillText(noteLines[j], PADDING, lineY);
                    }

                    lineY += NOTE_LINE_HEIGHT;
                }
            }

            // 板块之间的细分隔线
            ctx.strokeStyle = "#EEEAF7";
            ctx.lineWidth = 1;
            ctx.beginPath();
            ctx.moveTo(PADDING, lineY + 6);
            ctx.lineTo(width - PADDING, lineY + 6);
            ctx.stroke();

            y += block.height;
            continue;
        }

        if (block.kind === "table") {
            drawSectionTitle(block.title, y);

            ctx.font = TEXT_FONT;
            ctx.fillStyle = "#3A3A44";
            ctx.textAlign = "left";
            ctx.textBaseline = "top";

            let lineY = y + SECTION_TITLE_HEIGHT;

            for (let j = 0; j < block.lines.length; j++) {
                if (block.lines[j] !== "") {
                    ctx.fillText(block.lines[j], PADDING, lineY);
                }

                lineY += LINE_HEIGHT;
            }

            drawAnalysisTable(ctx, block.table, PADDING, lineY, contentWidth);

            const tableBottom = lineY + analysisTableHeight(block.table);

            // 板块之间的细分隔线
            ctx.strokeStyle = "#EEEAF7";
            ctx.lineWidth = 1;
            ctx.beginPath();
            ctx.moveTo(PADDING, tableBottom + 6);
            ctx.lineTo(width - PADDING, tableBottom + 6);
            ctx.stroke();

            y += block.height;
            continue;
        }

        if (block.kind === "axisBlocks") {
            drawSectionTitle(block.title, y);

            ctx.font = TEXT_FONT;
            ctx.fillStyle = "#3A3A44";
            ctx.textAlign = "left";
            ctx.textBaseline = "top";

            let lineY = y + SECTION_TITLE_HEIGHT;

            for (let j = 0; j < block.lines.length; j++) {
                if (block.lines[j] !== "") {
                    ctx.fillText(block.lines[j], PADDING, lineY);
                }

                lineY += LINE_HEIGHT;
            }

            const axisBottom = drawAnalysisAxisBlocks(
                ctx,
                block.axisBlocks,
                PADDING,
                lineY,
                contentWidth);

            // 板块之间的细分隔线
            ctx.strokeStyle = "#EEEAF7";
            ctx.lineWidth = 1;
            ctx.beginPath();
            ctx.moveTo(PADDING, axisBottom + 6);
            ctx.lineTo(width - PADDING, axisBottom + 6);
            ctx.stroke();

            y += block.height;
            continue;
        }

        if (block.kind === "graph") {
            drawSectionTitle(block.title, y);

            ctx.font = TEXT_FONT;
            ctx.fillStyle = "#3A3A44";
            ctx.textAlign = "left";
            ctx.textBaseline = "top";

            let lineY = y + SECTION_TITLE_HEIGHT;

            for (let j = 0; j < block.lines.length; j++) {
                if (block.lines[j] !== "") {
                    ctx.fillText(block.lines[j], PADDING, lineY);
                }

                lineY += LINE_HEIGHT;
            }

            const graph = block.graph || {};
            const graphWidth = Number(graph.width) || 0;
            const graphLeft = PADDING + Math.max(0, (contentWidth - graphWidth) / 2);

            drawAnalysisPathGraph(ctx, graph, graphLeft, lineY);

            const graphBottom = lineY + (Number(graph.height) || 0);

            // 板块之间的细分隔线
            ctx.strokeStyle = "#EEEAF7";
            ctx.lineWidth = 1;
            ctx.beginPath();
            ctx.moveTo(PADDING, graphBottom + 6);
            ctx.lineTo(width - PADDING, graphBottom + 6);
            ctx.stroke();

            y += block.height;
            continue;
        }

        if (block.kind === "angleColumns") {
            drawSectionTitle(block.title, y);

            ctx.font = TEXT_FONT;
            ctx.fillStyle = "#3A3A44";
            ctx.textAlign = "left";
            ctx.textBaseline = "top";

            let lineY = y + SECTION_TITLE_HEIGHT;

            for (let j = 0; j < block.lines.length; j++) {
                if (block.lines[j] !== "") {
                    ctx.fillText(block.lines[j], PADDING, lineY);
                }

                lineY += LINE_HEIGHT;
            }

            const noteLines = Array.isArray(block.notes) ? block.notes : [];

            if (noteLines.length > 0) {
                ctx.font = NOTE_FONT;
                ctx.fillStyle = "#6B6B76";

                for (let j = 0; j < noteLines.length; j++) {
                    if (noteLines[j] !== "") {
                        ctx.fillText(noteLines[j], PADDING, lineY);
                    }

                    lineY += NOTE_LINE_HEIGHT;
                }
            }

            const angleBottom = drawAnalysisAngleColumns(
                ctx,
                block.angleLayout,
                PADDING,
                lineY,
                contentWidth);

            // 板块之间的细分隔线
            ctx.strokeStyle = "#EEEAF7";
            ctx.lineWidth = 1;
            ctx.beginPath();
            ctx.moveTo(PADDING, angleBottom + 6);
            ctx.lineTo(width - PADDING, angleBottom + 6);
            ctx.stroke();

            y += block.height;
            continue;
        }

        if (block.kind === "workOrderCards") {
            drawSectionTitle(block.title, y);

            ctx.font = TEXT_FONT;
            ctx.fillStyle = "#3A3A44";
            ctx.textAlign = "left";
            ctx.textBaseline = "top";

            let lineY = y + SECTION_TITLE_HEIGHT;

            for (let j = 0; j < block.lines.length; j++) {
                if (block.lines[j] !== "") {
                    ctx.fillText(block.lines[j], PADDING, lineY);
                }

                lineY += LINE_HEIGHT;
            }

            const noteLines = Array.isArray(block.notes) ? block.notes : [];

            if (noteLines.length > 0) {
                ctx.font = NOTE_FONT;
                ctx.fillStyle = "#6B6B76";

                for (let j = 0; j < noteLines.length; j++) {
                    if (noteLines[j] !== "") {
                        ctx.fillText(noteLines[j], PADDING, lineY);
                    }

                    lineY += NOTE_LINE_HEIGHT;
                }
            }

            const cardsBottom = drawAnalysisWorkOrderLayers(
                ctx,
                block.workOrderLayout,
                PADDING,
                lineY);

            // 板块之间的细分隔线
            ctx.strokeStyle = "#EEEAF7";
            ctx.lineWidth = 1;
            ctx.beginPath();
            ctx.moveTo(PADDING, cardsBottom + 6);
            ctx.lineTo(width - PADDING, cardsBottom + 6);
            ctx.stroke();

            y += block.height;
            continue;
        }

        if (block.kind === "placeholder") {
            drawSectionTitle(block.title, y);

            const boxTop = y + SECTION_TITLE_HEIGHT;
            const boxHeight = 64;

            ctx.save();
            ctx.setLineDash([6, 4]);
            ctx.fillStyle = "#FAF8FF";
            ctx.strokeStyle = "#B9A9EE";
            ctx.lineWidth = 1.5;
            ctx.beginPath();
            ctx.roundRect(PADDING, boxTop, contentWidth, boxHeight, 10);
            ctx.fill();
            ctx.stroke();
            ctx.restore();

            ctx.font = '600 15px "Microsoft YaHei", "Noto Sans SC", sans-serif';
            ctx.fillStyle = "#512BD4";
            ctx.textAlign = "center";
            ctx.textBaseline = "middle";
            ctx.fillText(block.text, width / 2, boxTop + boxHeight / 2);

            y += block.height;
            continue;
        }

        if (block.kind === "footer") {
            y += 20;

            ctx.strokeStyle = "#E6E2F2";
            ctx.lineWidth = 1;
            ctx.beginPath();
            ctx.moveTo(PADDING, y);
            ctx.lineTo(width - PADDING, y);
            ctx.stroke();

            y += 16;

            ctx.font = FOOTER_FONT;
            ctx.fillStyle = "#6B6B76";
            ctx.textBaseline = "top";

            ctx.textAlign = "left";
            ctx.fillText(data.meta || "", PADDING, y);

            ctx.textAlign = "right";
            ctx.fillText(data.generatedAt || "", width - PADDING, y);
        }
    }

    const blob = await canvasToBlob(canvas);

    if (await window.shapeGridTryShare(blob, fileName)) {
        return;
    }

    const url = URL.createObjectURL(blob);

    const link = document.createElement("a");
    link.href = url;
    link.download = fileName;
    link.style.display = "none";

    document.body.appendChild(link);

    // 等分享/下载流程结束后再释放 blob URL，避免移动端 fetch 时链接已失效。
    await window.shapeGridSaveOrShare(link, fileName);

    link.remove();

    URL.revokeObjectURL(url);
};

/*
 * 在指定位置绘制分析用的竖式图。
 * 复用 shape-grid.js 已有的 drawCell / drawGrid，保持与编辑器一致的配色。
 */
window.shapeGrid.drawAnalysisShape = function (
    ctx,
    state,
    left,
    top,
    cellWidth,
    cellHeight) {
    if (!ctx ||
        !state ||
        !state.cells ||
        state.columns <= 0 ||
        state.rows <= 0) {
        return;
    }

    const theme = resolveTheme(state);

    ctx.save();
    ctx.translate(left, top);

    for (let row = 0; row < state.rows; row++) {
        for (let column = 0; column < state.columns; column++) {
            const cell =
                state.cells[row * state.columns + column] ||
                { type: "empty" };

            drawCell(
                ctx,
                cell,
                column * cellWidth,
                row * cellHeight,
                cellWidth,
                cellHeight,
                theme,
                state.language);
        }
    }

    drawGrid(
        ctx,
        state.rows,
        state.columns,
        cellWidth,
        cellHeight,
        theme);

    drawAdhesion(ctx, state, 0, 0, cellWidth, cellHeight);

    ctx.restore();
};

/*
 * 制作路径节点里的固定尺寸预览：按 30px 单元格 1:1 绘制，不做缩放。
 * 复用 drawAnalysisShape 的配色与字形（c / S / 顶针黑条 + 颜色）。
 */
window.shapeGrid.renderAnalysisPreview = function (canvas, state, cellSize) {
    if (!canvas ||
        !state ||
        !state.cells ||
        state.columns <= 0 ||
        state.rows <= 0) {
        return;
    }

    const size = cellSize > 0 ? cellSize : 30;

    const width = state.columns * size;
    const height = state.rows * size;

    // CSS 尺寸固定为单元格尺寸总和，画布后备缓冲按 DPR 放大保持清晰。
    canvas.style.width = width + "px";
    canvas.style.height = height + "px";

    const dpr = window.devicePixelRatio || 1;

    canvas.width = Math.round(width * dpr);
    canvas.height = Math.round(height * dpr);

    const ctx = canvas.getContext("2d");

    if (!ctx) {
        return;
    }

    ctx.setTransform(dpr, 0, 0, dpr, 0, 0);
    ctx.clearRect(0, 0, width, height);

    window.shapeGrid.drawAnalysisShape(
        ctx,
        state,
        0,
        0,
        size,
        size);
};

/*
 * 分析页左侧信息区的自适应预览。
 *
 * 以 30px 单元格为 1:1 基准，等比缩小到父容器可用宽度，
 * 高度上限 maxHeight（默认 320px）；scale 不超过 1，因此小图形不会被放大。
 * 画布后备缓冲按 DPR 放大，CSS 尺寸按缩放后的逻辑尺寸设置。
 */
window.shapeGrid.renderAnalysisFit = function (canvas, state, cellSize, maxHeight) {
    if (!canvas ||
        !state ||
        !state.cells ||
        state.columns <= 0 ||
        state.rows <= 0) {
        return;
    }

    const size = cellSize > 0 ? cellSize : 30;
    const maxHeightValue = maxHeight > 0 ? maxHeight : 320;

    let attempts = 0;

    function draw() {
        if (!canvas.isConnected) {
            return;
        }

        const parent = canvas.parentElement;
        const availableWidth = parent ? parent.clientWidth : canvas.clientWidth;

        if (!(availableWidth > 0)) {
            attempts++;

            if (attempts < 20) {
                window.requestAnimationFrame(draw);
            }

            return;
        }

        const naturalWidth = state.columns * size;
        const naturalHeight = state.rows * size;

        // 只缩小不放大：scale 上限固定为 1。
        const scale = Math.min(
            1,
            availableWidth / naturalWidth,
            maxHeightValue / naturalHeight);

        const width = Math.max(1, Math.floor(naturalWidth * scale));
        const height = Math.max(1, Math.floor(naturalHeight * scale));

        canvas.style.width = width + "px";
        canvas.style.height = height + "px";

        const dpr = window.devicePixelRatio || 1;

        canvas.width = Math.round(width * dpr);
        canvas.height = Math.round(height * dpr);

        const ctx = canvas.getContext("2d");

        if (!ctx) {
            return;
        }

        ctx.setTransform(dpr, 0, 0, dpr, 0, 0);
        ctx.clearRect(0, 0, width, height);

        // 直接按缩放后的单元格尺寸绘制，避免 CSS 二次拉伸导致模糊。
        window.shapeGrid.drawAnalysisShape(
            ctx,
            state,
            0,
            0,
            width / state.columns,
            height / state.rows);
    }

    canvas._analysisFitDraw = draw;

    // 父容器宽度变化时重新适配；只关心宽度，避免高度变化触发自身循环。
    if (!canvas._analysisFitObserver &&
        typeof window.ResizeObserver === "function") {
        let lastWidth = -1;

        const observer = new window.ResizeObserver(function () {
            const parent = canvas.parentElement;
            const width = parent ? parent.clientWidth : 0;

            if (width !== lastWidth) {
                lastWidth = width;

                if (typeof canvas._analysisFitDraw === "function") {
                    canvas._analysisFitDraw();
                }
            }
        });

        canvas._analysisFitObserver = observer;

        if (canvas.parentElement) {
            observer.observe(canvas.parentElement);
        }
    }

    draw();
};

/* 组件卸载时断开观察器，避免页面跳转后留下引用。 */
window.shapeGrid.disposeAnalysisFit = function (canvas) {
    if (!canvas) {
        return;
    }

    if (canvas._analysisFitObserver) {
        canvas._analysisFitObserver.disconnect();
        canvas._analysisFitObserver = null;
    }

    canvas._analysisFitDraw = null;
};

/*
 * 制作路径节点右上角的类型小标签（顶P / 堆 / 块）。
 * 颜色与 C# 端和页面 CSS 保持一致：顶针青绿、堆叠橙、块绿。
 */
function drawAnalysisNodeKindTag(ctx, rect, tag, kind) {
    const TAG_FONT = '700 9px "Microsoft YaHei", "Noto Sans SC", sans-serif';
    const colors = {
        pin: "#0E7C86",
        stack: "#B26A00",
        block: "#2E7D32",
        "angle-pre": "#6A4CC3",
        "angle-cut": "#C62828",
        "angle-pin": "#0E7C86",
        "angle-weakdrop": "#00695C",
        "angle-exchange": "#8E24AA",
        "angle-stack": "#B26A00",
        "angle-support": "#3F51B5",
        "angle-crystallize": "#1565C0",
        "angle-target": "#2E7D32"
    };

    ctx.save();

    ctx.font = TAG_FONT;

    const tagWidth = Math.max(16, ctx.measureText(tag).width + 8);
    const tagHeight = 14;
    const tagX = rect.x + rect.width - tagWidth - 6;
    const tagY = rect.y + 6;

    ctx.fillStyle = colors[kind] || "#6B6B76";

    ctx.beginPath();
    ctx.roundRect(tagX, tagY, tagWidth, tagHeight, 6);
    ctx.fill();

    ctx.fillStyle = "#FFFFFF";
    ctx.textAlign = "center";
    ctx.textBaseline = "middle";
    ctx.fillText(tag, tagX + tagWidth / 2, tagY + tagHeight / 2);

    ctx.restore();
}

/*
 * 分析导出图里的制作路径节点图。
 *
 * 坐标来自 C# 的分层布局，节点尺寸与页面一致：
 * 宽 = 象限数 × 30 + 16，高 = 50 + 层数 × 30。
 * 预览固定 30px 单元格、1:1 绘制；图有多宽就画多宽，不缩放、不分片。
 * 废料节点淡显、虚线边框，指向废料的箭头为灰色虚线。
 * 顶针 / 堆叠 / 块用不同边框色与右上角小标签区分。
 * 角工序的节点只会有带图形的操作步：Collapse 已并入前一步、Note 只画小字行。
 * 算法 6 的顶针是中间态，后面还有逐块弱落（angle-weakdrop），
 * 末步才是 target；每个节点只画自己的快照，不存在「顶针即结果」的假设。
 */
function drawAnalysisPathGraph(ctx, graph, left, top) {
    const nodes = Array.isArray(graph.nodes) ? graph.nodes : [];
    const edges = Array.isArray(graph.edges) ? graph.edges : [];

    if (nodes.length === 0) {
        return;
    }

    const byId = {};

    for (let i = 0; i < nodes.length; i++) {
        byId[nodes[i].id] = nodes[i];
    }

    function rectOf(node) {
        return {
            x: left + node.x,
            y: top + node.y,
            width: node.width,
            height: node.height
        };
    }

    /*
     * 分层图锚点：跨层走「上排底边中点 → 下排顶边中点」，
     * 同层（交换 → 废料）走相对的侧边中点。
     */
    function edgeAnchors(node, other) {
        const a = rectOf(node);
        const b = rectOf(other);

        if (b.y >= a.y + a.height - 0.5) {
            return {
                start: { x: a.x + a.width / 2, y: a.y + a.height },
                end: { x: b.x + b.width / 2, y: b.y }
            };
        }

        if (a.y >= b.y + b.height - 0.5) {
            return {
                start: { x: a.x + a.width / 2, y: a.y },
                end: { x: b.x + b.width / 2, y: b.y + b.height }
            };
        }

        const rightward = b.x >= a.x;
        const aY = a.y + a.height / 2;
        const bY = b.y + b.height / 2;

        return rightward
            ? {
                start: { x: a.x + a.width, y: aY },
                end: { x: b.x, y: bY }
            }
            : {
                start: { x: a.x, y: aY },
                end: { x: b.x + b.width, y: bY }
            };
    }

    const TITLE_FONT = '600 11px "Microsoft YaHei", "Noto Sans SC", sans-serif';
    const NODE_FONT = '400 12px "Microsoft YaHei", "Noto Sans SC", sans-serif';

    // 先画卡片，箭头随后画在最上层，避免被卡片遮住。
    for (let i = 0; i < nodes.length; i++) {
        const node = nodes[i];
        const r = rectOf(node);

        let fillColor = "#FFFFFF";
        let strokeColor = "#D0D0D0";
        let lineWidth = 1.2;

        if (node.isWaste) {
            fillColor = "#FBFBFC";
            strokeColor = "#C4C4CC";
        }
        else if (node.isResult) {
            fillColor = "#FAF8FF";
            strokeColor = "#512BD4";
            lineWidth = 2;
        }
        else if (node.kind === "pin") {
            fillColor = "#F2FBFB";
            strokeColor = "#0E7C86";
            lineWidth = 2;
        }
        else if (node.kind === "stack") {
            fillColor = "#FFF8EE";
            strokeColor = "#B26A00";
            lineWidth = 2;
        }
        else if (node.kind === "block") {
            fillColor = "#F3FBF4";
            strokeColor = "#2E7D32";
            lineWidth = 2;
        }
        else if (node.kind === "angle-pre") {
            fillColor = "#F3F0FC";
            strokeColor = "#6A4CC3";
            lineWidth = 2;
        }
        else if (node.kind === "angle-cut") {
            fillColor = "#FFF1F1";
            strokeColor = "#C62828";
            lineWidth = 2;
        }
        else if (node.kind === "angle-pin") {
            fillColor = "#F2FBFB";
            strokeColor = "#0E7C86";
            lineWidth = 2;
        }
        else if (node.kind === "angle-weakdrop") {
            // 构造 E 的逐块弱落：蓝绿系，与顶针 / 切割区分。
            fillColor = "#E4F4F1";
            strokeColor = "#00695C";
            lineWidth = 2;
        }
        else if (node.kind === "angle-exchange") {
            // 多刀路线两刀之间的轮间交换：紫红色。
            fillColor = "#F7EBFA";
            strokeColor = "#8E24AA";
            lineWidth = 2;
        }
        else if (node.kind === "angle-support") {
            // 构造 C 的支柱交接步骤：紫蓝色边框，与其它步骤区分。
            fillColor = "#EEF1FC";
            strokeColor = "#3F51B5";
            lineWidth = 2;
        }
        else if (node.kind === "angle-stack") {
            // 构造 C 的逐层堆叠步骤：与「堆」标签同一橙色，靠标签与「落」区分。
            fillColor = "#FFF8EE";
            strokeColor = "#B26A00";
            lineWidth = 2;
        }
        else if (node.kind === "angle-crystallize") {
            fillColor = "#F0F7FF";
            strokeColor = "#1565C0";
            lineWidth = 2;
        }
        else if (node.kind === "angle-target") {
            fillColor = "#F3FBF4";
            strokeColor = "#2E7D32";
            lineWidth = 2;
        }

        ctx.fillStyle = fillColor;
        ctx.strokeStyle = strokeColor;
        ctx.lineWidth = lineWidth;

        ctx.save();

        // 废料节点使用虚线边框。
        if (node.isWaste) {
            ctx.setLineDash([5, 4]);
        }

        ctx.beginPath();
        ctx.roundRect(r.x, r.y, r.width, r.height, 12);
        ctx.fill();
        ctx.stroke();

        ctx.restore();

        // 标题最多两行，与页面卡片一致
        ctx.font = TITLE_FONT;
        ctx.fillStyle = node.isWaste ? "#9A9AA5" : "#4A3F72";
        ctx.textAlign = "left";
        ctx.textBaseline = "top";

        const kindTag = String(node.kindTag || "");

        // 角工序的类型标签最多两个字，给右上角多留一点空间。
        const isAngleNode =
            typeof node.kind === "string" &&
            node.kind.indexOf("angle-") === 0;

        const titleReserve = kindTag
            ? (isAngleNode ? 34 : 26)
            : 0;

        const titleLines = wrapAnalysisText(
            ctx,
            node.title || "",
            TITLE_FONT,
            Math.max(20, r.width - 14 - titleReserve),
            false);

        for (let line = 0; line < Math.min(2, titleLines.length); line++) {
            let text = titleLines[line];

            if (line === 1 && titleLines.length > 2) {
                text += "…";
            }

            ctx.fillText(text, r.x + 7, r.y + 7 + line * 13);
        }

        // 顶针 / 堆叠 / 块：右上角类型小标签，与页面一致
        if (kindTag) {
            drawAnalysisNodeKindTag(ctx, r, kindTag, node.kind);
        }

        // 预览：与页面相同的 30px 单元格，不做缩放；废料降低对比度
        if (node.state) {
            if (node.isWaste) {
                ctx.save();
                ctx.globalAlpha = 0.55;
            }

            window.shapeGrid.drawAnalysisShape(
                ctx,
                node.state,
                r.x + 8,
                r.y + 37,
                30,
                30);

            if (node.isWaste) {
                ctx.restore();
            }
        }
        else if (node.isPending) {
            ctx.font = NODE_FONT;
            ctx.fillStyle = "#8B7BBF";
            ctx.textAlign = "center";
            ctx.textBaseline = "middle";
            ctx.fillText(
                "待接入",
                r.x + r.width / 2,
                r.y + 37 + (r.height - 37) / 2);
        }
    }

    // 箭头：从节点边缘出发，指向下一个节点边缘
    for (let i = 0; i < edges.length; i++) {
        const edge = edges[i];
        const from = byId[edge.fromId];
        const to = byId[edge.toId];

        if (!from || !to) {
            continue;
        }

        const anchors = edgeAnchors(from, to);
        const a1 = anchors.start;
        const a2 = anchors.end;

        let vx = a2.x - a1.x;
        let vy = a2.y - a1.y;
        const len = Math.max(1, Math.sqrt(vx * vx + vy * vy));

        vx /= len;
        vy /= len;

        const tipX = a2.x + vx * 1;
        const tipY = a2.y + vy * 1;

        ctx.save();

        if (edge.isWaste) {
            ctx.strokeStyle = "#9A9AA5";
            ctx.fillStyle = "#9A9AA5";
            ctx.setLineDash([5, 4]);
        }
        else {
            ctx.strokeStyle = "#512BD4";
            ctx.fillStyle = "#512BD4";
        }

        ctx.lineWidth = 2;

        ctx.beginPath();
        ctx.moveTo(a1.x - vx * 1, a1.y - vy * 1);
        ctx.lineTo(tipX, tipY);
        ctx.stroke();

        const head = 11;
        const half = 5;
        const bx = tipX - vx * head;
        const by = tipY - vy * head;

        ctx.beginPath();
        ctx.moveTo(tipX, tipY);
        ctx.lineTo(bx - vy * half, by + vx * half);
        ctx.lineTo(bx + vy * half, by - vx * half);
        ctx.closePath();
        ctx.fill();

        ctx.restore();

        /*
         * 箭头标签（半边工序的「半破」）：画在箭头中点上方，
         * 白底小圆角矩形保证在箭头与卡片背景上都可读。
         */
        if (edge.label) {
            const labelText = String(edge.label);
            const midX = (a1.x + tipX) / 2;
            const midY = (a1.y + tipY) / 2 - 12;

            ctx.save();
            ctx.font = '700 10px "Microsoft YaHei", "Noto Sans SC", sans-serif';
            ctx.textAlign = "center";
            ctx.textBaseline = "middle";

            const labelWidth = Math.max(20, ctx.measureText(labelText).width + 10);
            const labelHeight = 16;

            ctx.fillStyle = "#FFF1F1";
            ctx.strokeStyle = "#E7B6B6";
            ctx.lineWidth = 1;
            ctx.beginPath();
            ctx.roundRect(
                midX - labelWidth / 2,
                midY - labelHeight / 2,
                labelWidth,
                labelHeight,
                7);
            ctx.fill();
            ctx.stroke();

            ctx.fillStyle = "#C62828";
            ctx.fillText(labelText, midX, midY);

            ctx.restore();
        }
    }
}

/*
 * 文本换行：中文按字拆，英文/数字/公式按词拆，
 * 避免长方向列表或短代码把画布撑出边界。
 */
function wrapAnalysisText(
    measure,
    text,
    font,
    maxWidth,
    breakAll) {
    const value =
        text === null ||
            text === undefined
            ? ""
            : String(text);

    if (!value) {
        return [""];
    }

    measure.font = font;

    const tokens =
        breakAll
            ? Array.from(value)
            : tokenizeAnalysisText(value);

    const lines = [];

    let line = "";

    for (let i = 0; i < tokens.length; i++) {
        const token = tokens[i];

        if (token === "\n") {
            lines.push(line);
            line = "";
            continue;
        }

        const candidate = line + token;

        if (line !== "" &&
            measure.measureText(candidate).width > maxWidth) {
            lines.push(line.replace(/\s+$/, ""));
            line = token.replace(/^\s+/, "");
        }
        else {
            line = candidate;
        }
    }

    lines.push(line);

    return lines;
}

function tokenizeAnalysisText(text) {
    const tokens = [];

    let word = "";

    function flush() {
        if (word !== "") {
            tokens.push(word);
            word = "";
        }
    }

    for (const ch of Array.from(text)) {
        if (/[A-Za-z0-9_+\-./#:()=]/.test(ch)) {
            word += ch;
        }
        else if (/\s/.test(ch)) {
            flush();
            tokens.push(" ");
        }
        else {
            flush();
            tokens.push(ch);
        }
    }

    flush();

    return tokens;
}

/*
 * 分析导出表格的版式：行高 22px、字号 12px，中文沿用同一套字体栈。
 * 表格列等宽，列宽 = 画布内容宽度 / 列数，文本过长时截断并加省略号。
 */
const ANALYSIS_TABLE_ROW_HEIGHT = 22;

const ANALYSIS_TABLE_FONT = '400 12px "Microsoft YaHei", "Noto Sans SC", sans-serif';

const ANALYSIS_TABLE_HEADER_FONT = '700 12px "Microsoft YaHei", "Noto Sans SC", sans-serif';

/* 表格总高度：表头一行 + 表体若干行，末尾留 8px 给板块分隔线。 */
function analysisTableHeight(table) {
    const bodyRows = table && Array.isArray(table.rows) ? table.rows.length : 0;

    return (1 + bodyRows) * ANALYSIS_TABLE_ROW_HEIGHT + 8;
}

/*
 * 把 section.table 归一化成 { headers: string[], rows: string[][], rowStyles: string[] }，
 * 空表格返回 null。
 *
 * rowStyles 必须一起带过来：drawAnalysisTable 按 rowStyles[row] 选颜色，
 * 之前这里只返回 headers/rows，行样式在归一化时被丢掉，导致所有表格行都画成默认深灰
 * （看起来是黑色），页面上「绿色合法 / 红色不合法」在导出图里完全失效。
 */
function normalizeAnalysisTable(table) {
    if (!table || typeof table !== "object") {
        return null;
    }

    const headers = Array.isArray(table.headers)
        ? table.headers.map(function (value) {
            return value === null || value === undefined ? "" : String(value);
        })
        : [];

    const rows = [];

    if (Array.isArray(table.rows)) {
        for (let i = 0; i < table.rows.length; i++) {
            const rawRow = table.rows[i];

            rows.push(
                Array.isArray(rawRow)
                    ? rawRow.map(function (value) {
                        return value === null || value === undefined ? "" : String(value);
                    })
                    : []);
        }
    }

    const rowStyles = Array.isArray(table.rowStyles)
        ? table.rowStyles.map(function (value) {
            return value === null || value === undefined ? "" : String(value);
        })
        : [];

    if (headers.length === 0 && rows.length === 0) {
        return null;
    }

    return { headers: headers, rows: rows, rowStyles: rowStyles };
}

/*
 * 单元格文本截断：超出列宽时从尾部删字并补一个省略号。
 * 用 Array.from 拆字，避免把中文/emoji 的代理对截成半个。
 */
function truncateAnalysisText(ctx, text, font, maxWidth) {
    const value = text === null || text === undefined ? "" : String(text);

    if (!value || maxWidth <= 0) {
        return "";
    }

    ctx.font = font;

    if (ctx.measureText(value).width <= maxWidth) {
        return value;
    }

    const chars = Array.from(value);
    const ellipsis = "…";

    let length = chars.length;

    while (length > 0 &&
        ctx.measureText(chars.slice(0, length).join("") + ellipsis).width > maxWidth) {
        length--;
    }

    return length > 0
        ? chars.slice(0, length).join("") + ellipsis
        : "";
}

/*
 * 在画布上画一个等宽列表格：表头底色 + 行间分隔线 + 外框。
 * 表格左边界和宽度由调用方给出，不含标题和说明文本。
 */
function drawAnalysisTable(ctx, table, left, top, tableWidth) {
    const headers = table.headers;
    const rows = table.rows;

    let columnCount = headers.length;

    for (let i = 0; i < rows.length; i++) {
        if (rows[i].length > columnCount) {
            columnCount = rows[i].length;
        }
    }

    if (columnCount === 0) {
        columnCount = 1;
    }

    const columnWidth = tableWidth / columnCount;
    const cellPadding = 8;
    const textWidth = Math.max(0, columnWidth - cellPadding * 2);
    const rowMiddle = ANALYSIS_TABLE_ROW_HEIGHT / 2;

    let rowTop = top;

    // 表头：淡紫底色，与站点主色 #512bd4 同一色系。
    ctx.fillStyle = "#F3F0FC";
    ctx.fillRect(left, rowTop, tableWidth, ANALYSIS_TABLE_ROW_HEIGHT);

    ctx.font = ANALYSIS_TABLE_HEADER_FONT;
    ctx.fillStyle = "#4A3F72";
    ctx.textAlign = "left";
    ctx.textBaseline = "middle";

    for (let column = 0; column < columnCount; column++) {
        const text = truncateAnalysisText(
            ctx,
            headers[column] || "",
            ANALYSIS_TABLE_HEADER_FONT,
            textWidth);

        ctx.fillText(
            text,
            left + column * columnWidth + cellPadding,
            rowTop + rowMiddle);
    }

    rowTop += ANALYSIS_TABLE_ROW_HEIGHT;

    // 表体：隔行浅色底 + 每行下方一条分隔线。
    ctx.font = ANALYSIS_TABLE_FONT;
    ctx.textAlign = "left";
    ctx.textBaseline = "middle";

    for (let row = 0; row < rows.length; row++) {
        if (row % 2 === 1) {
            ctx.fillStyle = "#FBFAFE";
            ctx.fillRect(left, rowTop, tableWidth, ANALYSIS_TABLE_ROW_HEIGHT);
        }

        const rowStyle = table.rowStyles && table.rowStyles[row];

        ctx.fillStyle = rowStyle === "ok"
            ? "#2E9E5B"
            : (rowStyle === "bad" ? "#D64545" : "#3A3A44");

        for (let column = 0; column < columnCount; column++) {
            const text = truncateAnalysisText(
                ctx,
                rows[row][column] || "",
                ANALYSIS_TABLE_FONT,
                textWidth);

            ctx.fillText(
                text,
                left + column * columnWidth + cellPadding,
                rowTop + rowMiddle);
        }

        rowTop += ANALYSIS_TABLE_ROW_HEIGHT;

        ctx.strokeStyle = "#EEEAF7";
        ctx.lineWidth = 1;
        ctx.beginPath();
        ctx.moveTo(left, rowTop);
        ctx.lineTo(left + tableWidth, rowTop);
        ctx.stroke();
    }

    // 外框：让表格与上下文本行区分开。
    ctx.strokeStyle = "#E6E2F2";
    ctx.lineWidth = 1;
    ctx.strokeRect(left, top, tableWidth, (1 + rows.length) * ANALYSIS_TABLE_ROW_HEIGHT);
}

/*
 * 轴块卡片的版式：块标题 + 块内若干行方向文本。
 * 方向文本按内容宽度自动换行，块内不出现横向溢出，也不依赖表格行样式。
 */
const ANALYSIS_AXIS_TITLE_FONT = '700 14px "Microsoft YaHei", "Noto Sans SC", sans-serif';

const ANALYSIS_AXIS_ITEM_FONT = '400 13px "Microsoft YaHei", "Noto Sans SC", sans-serif';

/* 与页面的合法 / 不合法颜色保持一致 */
const ANALYSIS_AXIS_LEGAL_COLOR = "#2E9E5B";

const ANALYSIS_AXIS_ILLEGAL_COLOR = "#D64545";

const ANALYSIS_AXIS_CARD_PADDING = 12;

const ANALYSIS_AXIS_TITLE_HEIGHT = 24;

const ANALYSIS_AXIS_ROW_HEIGHT = 21;

const ANALYSIS_AXIS_ITEM_GAP = 18;

const ANALYSIS_AXIS_CARD_GAP = 10;

/* 把 section.axisBlocks 归一化成 [{ title, items: [{ text, isLegal }] }]，跳过空块。 */
function normalizeAnalysisAxisBlocks(rawBlocks) {
    if (!Array.isArray(rawBlocks)) {
        return [];
    }

    const result = [];

    for (let i = 0; i < rawBlocks.length; i++) {
        const raw = rawBlocks[i];

        if (!raw || typeof raw !== "object") {
            continue;
        }

        const items = [];
        const rawItems = Array.isArray(raw.items) ? raw.items : [];

        for (let j = 0; j < rawItems.length; j++) {
            const rawItem = rawItems[j];

            if (!rawItem || typeof rawItem !== "object") {
                continue;
            }

            const text = rawItem.text === null || rawItem.text === undefined
                ? ""
                : String(rawItem.text);

            if (text === "") {
                continue;
            }

            items.push({ text: text, isLegal: !!rawItem.isLegal });
        }

        if (items.length === 0) {
            continue;
        }

        result.push({
            title: raw.title === null || raw.title === undefined
                ? ""
                : String(raw.title),
            items: items
        });
    }

    return result;
}

/*
 * 轴块排版：先把每个方向文本量出来，一行放不下就折到下一行。
 *
 * 返回 { height, blocks: [{ title, height, rows: [[{ text, isLegal, width }]] }] }，
 * 没有可用轴块时返回 null。宽度在排版阶段算好、绘制阶段直接复用，
 * 避免两次测量不一致导致卡片高度与实际内容错位。
 */
function layoutAnalysisAxisBlocks(measure, rawBlocks, maxWidth) {
    const cards = normalizeAnalysisAxisBlocks(rawBlocks);

    if (cards.length === 0) {
        return null;
    }

    const contentWidth = Math.max(
        40,
        maxWidth - ANALYSIS_AXIS_CARD_PADDING * 2);

    const blocks = [];
    let totalHeight = 0;

    for (let i = 0; i < cards.length; i++) {
        const card = cards[i];
        const rows = [];
        let row = [];
        let rowWidth = 0;

        measure.font = ANALYSIS_AXIS_ITEM_FONT;

        for (let j = 0; j < card.items.length; j++) {
            const item = card.items[j];

            let text = item.text;
            let width = measure.measureText(text).width;

            // 单个方向比整行还宽时截断，保证块内不横向溢出。
            if (width > contentWidth) {
                text = truncateAnalysisText(
                    measure,
                    item.text,
                    ANALYSIS_AXIS_ITEM_FONT,
                    contentWidth);

                width = measure.measureText(text).width;
            }

            if (row.length > 0 &&
                rowWidth + ANALYSIS_AXIS_ITEM_GAP + width > contentWidth) {
                rows.push(row);
                row = [];
                rowWidth = 0;
            }

            row.push({ text: text, isLegal: item.isLegal, width: width });
            rowWidth += (row.length > 1 ? ANALYSIS_AXIS_ITEM_GAP : 0) + width;
        }

        if (row.length > 0) {
            rows.push(row);
        }

        const cardHeight =
            ANALYSIS_AXIS_CARD_PADDING * 2 +
            ANALYSIS_AXIS_TITLE_HEIGHT +
            rows.length * ANALYSIS_AXIS_ROW_HEIGHT;

        blocks.push({ title: card.title, height: cardHeight, rows: rows });
        totalHeight += cardHeight;

        if (i < cards.length - 1) {
            totalHeight += ANALYSIS_AXIS_CARD_GAP;
        }
    }

    return { height: totalHeight, blocks: blocks };
}

/*
 * 画轴块：每块一张圆角卡片，上方块标题，下方按排版好的行逐个上色绘制方向文本。
 * 颜色只取自 isLegal：合法 #2E9E5B，不合法 #D64545。
 * 返回整组轴块的下边界（不含卡片间距），供板块分隔线定位。
 */
function drawAnalysisAxisBlocks(ctx, layout, left, top, cardWidth) {
    if (!layout || !Array.isArray(layout.blocks) || layout.blocks.length === 0) {
        return top;
    }

    let cardTop = top;

    for (let i = 0; i < layout.blocks.length; i++) {
        const block = layout.blocks[i];

        ctx.save();
        ctx.fillStyle = "#FBFAFE";
        ctx.strokeStyle = "#E6E2F2";
        ctx.lineWidth = 1;
        ctx.beginPath();
        ctx.roundRect(left, cardTop, cardWidth, block.height, 10);
        ctx.fill();
        ctx.stroke();
        ctx.restore();

        ctx.font = ANALYSIS_AXIS_TITLE_FONT;
        ctx.fillStyle = "#4527A0";
        ctx.textAlign = "left";
        ctx.textBaseline = "middle";
        ctx.fillText(
            block.title,
            left + ANALYSIS_AXIS_CARD_PADDING,
            cardTop + ANALYSIS_AXIS_CARD_PADDING + ANALYSIS_AXIS_TITLE_HEIGHT / 2);

        ctx.font = ANALYSIS_AXIS_ITEM_FONT;

        let rowTop = cardTop +
            ANALYSIS_AXIS_CARD_PADDING +
            ANALYSIS_AXIS_TITLE_HEIGHT;

        for (let r = 0; r < block.rows.length; r++) {
            const row = block.rows[r];
            let textLeft = left + ANALYSIS_AXIS_CARD_PADDING;

            for (let c = 0; c < row.length; c++) {
                const item = row[c];

                ctx.fillStyle = item.isLegal
                    ? ANALYSIS_AXIS_LEGAL_COLOR
                    : ANALYSIS_AXIS_ILLEGAL_COLOR;

                ctx.fillText(
                    item.text,
                    textLeft,
                    rowTop + ANALYSIS_AXIS_ROW_HEIGHT / 2);

                textLeft += item.width + ANALYSIS_AXIS_ITEM_GAP;
            }

            rowTop += ANALYSIS_AXIS_ROW_HEIGHT;
        }

        cardTop += block.height + ANALYSIS_AXIS_CARD_GAP;
    }

    return top + layout.height;
}

/*
 * 角的工序导出：每列一张卡片。
 *
 * 卡片 = 标题行（角 N · 简单角 / 碎晶角 · 构造 X）+ 内容：
 * 简单角一行说明；碎晶角一条步骤节点链（Graph）+ Note 步骤的小字行；
 * 未完全验证时在节点链后追加「该列工序尚未完全验证」、Note 与 Limitations 小字。
 * Collapse 在 C# 排版时已并入前一步、Note 只出文字，节点链里不会出现这两种节点。
 */
const ANALYSIS_ANGLE_CARD_PADDING = 12;

const ANALYSIS_ANGLE_CARD_GAP = 12;

const ANALYSIS_ANGLE_TITLE_FONT = '700 15px "Microsoft YaHei", "Noto Sans SC", sans-serif';

const ANALYSIS_ANGLE_TITLE_LINE_HEIGHT = 22;

const ANALYSIS_ANGLE_BODY_FONT = '400 13px "Microsoft YaHei", "Noto Sans SC", sans-serif';

const ANALYSIS_ANGLE_BODY_LINE_HEIGHT = 20;

const ANALYSIS_ANGLE_STATUS_FONT = '700 12px "Microsoft YaHei", "Noto Sans SC", sans-serif';

const ANALYSIS_ANGLE_STATUS_LINE_HEIGHT = 20;

const ANALYSIS_ANGLE_NOTE_FONT = '400 12px "Microsoft YaHei", "Noto Sans SC", sans-serif';

const ANALYSIS_ANGLE_NOTE_LINE_HEIGHT = 17;

/* 造塔子配方步骤名：小字、紫蓝色，与支柱交接步骤同一色系。 */
const ANALYSIS_ANGLE_SUBRECIPE_FONT = '400 12px "Microsoft YaHei", "Noto Sans SC", sans-serif';

const ANALYSIS_ANGLE_SUBRECIPE_LINE_HEIGHT = 17;

const ANALYSIS_ANGLE_SUBRECIPE_COLOR = "#3F51B5";

const ANALYSIS_ANGLE_GRAPH_GAP = 10;

/*
 * 半边工序（n/2 列一起做的那一刀）：紫色系小标题 + 与主链同款的节点图。
 * 标题行已经写了候选名与配对列，这里只画「半边工序 · 配对列 …」一行。
 */
const ANALYSIS_ANGLE_HALF_FONT = '700 13px "Microsoft YaHei", "Noto Sans SC", sans-serif';

const ANALYSIS_ANGLE_HALF_LINE_HEIGHT = 20;

const ANALYSIS_ANGLE_HALF_GAP = 12;

const ANALYSIS_ANGLE_HALF_COLOR = "#5E35B1";

const ANALYSIS_ANGLE_TITLE_COLOR = "#4527A0";

const ANALYSIS_ANGLE_SIMPLE_COLOR = "#2E9E5B";

const ANALYSIS_ANGLE_STATUS_COLOR = "#C62828";

const ANALYSIS_ANGLE_NOTE_COLOR = "#6B6B76";

/* 把导出 payload 里的字符串数组归一化成去掉空项的数组。 */
function normalizeAnalysisStringList(raw) {
    if (!Array.isArray(raw)) {
        return [];
    }

    return raw
        .map(function (value) {
            return value === null || value === undefined ? "" : String(value);
        })
        .filter(function (value) {
            return value !== "";
        });
}

/* 把 section.angleColumns 归一化成页面/导出共用的字段，跳过空项。 */
function normalizeAnalysisAngleColumns(rawColumns) {
    if (!Array.isArray(rawColumns)) {
        return [];
    }

    const result = [];

    for (let i = 0; i < rawColumns.length; i++) {
        const raw = rawColumns[i];

        if (!raw || typeof raw !== "object") {
            continue;
        }

        const graph = raw.graph &&
            typeof raw.graph === "object" &&
            Array.isArray(raw.graph.nodes) &&
            raw.graph.nodes.length > 0
            ? raw.graph
            : null;

        const limitations = Array.isArray(raw.limitations)
            ? raw.limitations
                .map(function (value) {
                    return value === null || value === undefined ? "" : String(value);
                })
                .filter(function (value) {
                    return value !== "";
                })
            : [];

        const subRecipeLines = Array.isArray(raw.subRecipeLines)
            ? raw.subRecipeLines
                .map(function (value) {
                    return value === null || value === undefined ? "" : String(value);
                })
                .filter(function (value) {
                    return value !== "";
                })
            : [];

        /*
         * 说明步骤（Kind == Note）只作为文字：主链与半边链各一组，
         * 导出时画在节点链下方，不生成节点。
         */
        const stepNotes = normalizeAnalysisStringList(raw.stepNotes);

        const halfStepNotes = normalizeAnalysisStringList(raw.halfStepNotes);

        /* 半边工序：标题为空表示这一列没有半边工序，整块跳过。 */
        const halfGraph = raw.halfGraph &&
            typeof raw.halfGraph === "object" &&
            Array.isArray(raw.halfGraph.nodes) &&
            raw.halfGraph.nodes.length > 0
            ? raw.halfGraph
            : null;

        const halfLimitations = Array.isArray(raw.halfLimitations)
            ? raw.halfLimitations
                .map(function (value) {
                    return value === null || value === undefined ? "" : String(value);
                })
                .filter(function (value) {
                    return value !== "";
                })
            : [];

        const halfTitle = raw.halfTitle === null || raw.halfTitle === undefined
            ? ""
            : String(raw.halfTitle);

        result.push({
            title: raw.title === null || raw.title === undefined ? "" : String(raw.title),
            kindText: raw.kindText === null || raw.kindText === undefined ? "" : String(raw.kindText),
            showKindChip: raw.showKindChip === undefined ? true : !!raw.showKindChip,
            algorithmText: raw.algorithmText === null || raw.algorithmText === undefined
                ? ""
                : String(raw.algorithmText),
            constructionText: raw.constructionText === null || raw.constructionText === undefined
                ? ""
                : String(raw.constructionText),
            rankText: raw.rankText === null || raw.rankText === undefined
                ? ""
                : String(raw.rankText),
            subRecipeLines: subRecipeLines,
            isHalfMerged: !!raw.isHalfMerged,
            halfTargetLine: raw.halfTargetLine === null || raw.halfTargetLine === undefined
                ? ""
                : String(raw.halfTargetLine),
            halfTitle: halfTitle,
            halfCandidateText: raw.halfCandidateText === null || raw.halfCandidateText === undefined
                ? ""
                : String(raw.halfCandidateText),
            halfColumnsText: raw.halfColumnsText === null || raw.halfColumnsText === undefined
                ? ""
                : String(raw.halfColumnsText),
            halfPairColumnsText: raw.halfPairColumnsText === null || raw.halfPairColumnsText === undefined
                ? ""
                : String(raw.halfPairColumnsText),
            halfIsComplete: raw.halfIsComplete === undefined ? true : !!raw.halfIsComplete,
            halfStatusText: raw.halfStatusText === null || raw.halfStatusText === undefined
                ? ""
                : String(raw.halfStatusText),
            halfNote: raw.halfNote === null || raw.halfNote === undefined
                ? ""
                : String(raw.halfNote),
            halfLimitations: halfLimitations,
            halfStepNotes: halfStepNotes,
            halfGraph: halfGraph,
            isSimple: !!raw.isSimple,
            isComplete: !!raw.isComplete,
            statusText: raw.statusText === null || raw.statusText === undefined
                ? ""
                : String(raw.statusText),
            simpleText: raw.simpleText === null || raw.simpleText === undefined
                ? ""
                : String(raw.simpleText),
            note: raw.note === null || raw.note === undefined ? "" : String(raw.note),
            stepNotes: stepNotes,
            limitations: limitations,
            graph: graph
        });
    }

    return result;
}

/*
 * 把说明步骤（Kind == Note）的文字按小字宽度换行，行首统一加「说明 · 」，
 * 与页面上的 .angle-work-step-note 文案保持一致。不产生节点。
 */
function wrapAngleStepNotes(measure, notes, width) {
    const lines = [];

    if (!Array.isArray(notes)) {
        return lines;
    }

    for (let i = 0; i < notes.length; i++) {
        const wrapped = wrapAnalysisText(
            measure,
            "说明 · " + notes[i],
            ANALYSIS_ANGLE_NOTE_FONT,
            width,
            false);

        for (let k = 0; k < wrapped.length; k++) {
            lines.push(wrapped[k]);
        }
    }

    return lines;
}

/*
 * 角工序卡片排版：先把标题、说明、节点链高度都量出来，绘制时不再测量。
 * 返回 { height, cards, cardWidth, innerWidth }；没有列时返回 null。
 */
function layoutAnalysisAngleColumns(measure, rawColumns, maxWidth) {
    const columns = normalizeAnalysisAngleColumns(rawColumns);

    if (columns.length === 0) {
        return null;
    }

    const cardWidth = Math.max(120, maxWidth);
    const innerWidth = Math.max(40, cardWidth - ANALYSIS_ANGLE_CARD_PADDING * 2);

    const cards = [];
    let totalHeight = 0;

    for (let i = 0; i < columns.length; i++) {
        const column = columns[i];

        // 与页面一致：无晶体 / Simple 隐藏分类芯片，避免「简单角 · 简单角」。
        const headerParts = [column.title];

        if (!column.isHalfMerged) {
            if (column.showKindChip) {
                headerParts.push(column.kindText);
            }

            /*
             * 半边工序：与页面标题行一致，「半边工序」标签跟在分类后面，
             * 再跟候选名与配对列提示（例如「候选3·临时晶体+保险丝」「与列 2 一起做」）。
             */
            if (column.halfTitle !== "") {
                headerParts.push(column.halfTitle);

                if (column.halfCandidateText !== "") {
                    headerParts.push(column.halfCandidateText);
                }

                if (column.halfColumnsText !== "") {
                    headerParts.push(column.halfColumnsText);
                }
            }

            if (column.algorithmText !== "") {
                headerParts.push(column.algorithmText);
            }

            if (column.constructionText !== "") {
                headerParts.push(column.constructionText);
            }

            if (column.rankText !== "") {
                headerParts.push(column.rankText);
            }

            // 与页面标题行的「尚未完全验证」状态标签保持一致。
            if (!column.isComplete) {
                headerParts.push("尚未完全验证");
            }
        }

        const headerText = headerParts
            .filter(function (part) {
                return part !== "";
            })
            .join(" · ");

        measure.font = ANALYSIS_ANGLE_TITLE_FONT;

        const headerLines = wrapAnalysisText(
            measure,
            headerText,
            ANALYSIS_ANGLE_TITLE_FONT,
            innerWidth,
            false);

        const simpleLines = [];
        const statusLines = [];
        const noteLines = [];
        const limitationTitleLines = [];
        const limitationLines = [];

        /*
         * 造塔子配方：导出只列步骤名，按小字字号换行。
         * 高度在排版阶段算好，绘制阶段直接复用，避免卡片高度与内容错位。
         */
        const subRecipeLines = [];

        for (let k = 0; k < column.subRecipeLines.length; k++) {
            const wrapped = wrapAnalysisText(
                measure,
                column.subRecipeLines[k],
                ANALYSIS_ANGLE_SUBRECIPE_FONT,
                innerWidth,
                false);

            for (let n = 0; n < wrapped.length; n++) {
                subRecipeLines.push(wrapped[n]);
            }
        }

        let graph = null;
        let graphHeight = 0;
        let bodyHeight = 0;

        /*
         * 说明步骤（Kind == Note）只是一行小字：不画节点，也不占节点链宽度。
         * 主链与半边链各自一组，换行后按小字行高计入卡片高度。
         */
        const stepNoteLines = wrapAngleStepNotes(measure, column.stepNotes, innerWidth);

        /*
         * 半边工序：一行小标题（「半边工序 · 配对列 列 1、列 2」）+ 步骤节点链
         * + 未完成时的小字。候选名与配对列提示已经写进卡片标题行，这里不重复。
         */
        const halfTitleLines = [];
        const halfSubtitleLines = [];
        const halfTargetLines = [];
        const halfStatusLines = [];
        const halfNoteLines = [];
        const halfStepNoteLines = [];
        const halfLimitTitleLines = [];
        const halfLimitLines = [];
        let halfGraph = null;
        let halfGraphHeight = 0;
        let halfHeight = 0;

        if (column.halfTitle !== "") {
            if (column.isHalfMerged) {
                /*
                 * 合并卡片：标题已经单独占一行（角 1 + 角 2），副标题只写
                 * 「半边工序 · 候选X」，不再重复配对列。
                 */
                const halfSubtitle = column.halfCandidateText === ""
                    ? column.halfTitle
                    : column.halfTitle + " · " + column.halfCandidateText;

                const halfSubtitleWrapped = wrapAnalysisText(
                    measure,
                    halfSubtitle,
                    ANALYSIS_ANGLE_HALF_FONT,
                    innerWidth,
                    false);

                for (let k = 0; k < halfSubtitleWrapped.length; k++) {
                    halfSubtitleLines.push(halfSubtitleWrapped[k]);
                }

                halfHeight =
                    halfSubtitleLines.length * ANALYSIS_ANGLE_HALF_LINE_HEIGHT;
            }
            else {
                const halfHeading = column.halfPairColumnsText === ""
                    ? column.halfTitle
                    : column.halfTitle + " · 配对列 " + column.halfPairColumnsText;

                const halfWrapped = wrapAnalysisText(
                    measure,
                    halfHeading,
                    ANALYSIS_ANGLE_HALF_FONT,
                    innerWidth,
                    false);

                for (let k = 0; k < halfWrapped.length; k++) {
                    halfTitleLines.push(halfWrapped[k]);
                }

                halfHeight =
                    ANALYSIS_ANGLE_HALF_GAP +
                    halfTitleLines.length * ANALYSIS_ANGLE_HALF_LINE_HEIGHT;
            }

            if (column.halfGraph) {
                halfGraph = column.halfGraph;
                halfGraphHeight = Number(halfGraph.height) || 0;
                halfHeight += halfGraphHeight + ANALYSIS_ANGLE_GRAPH_GAP;
            }

            // 半边链的说明步骤同样只在链下方以小字列出。
            const halfStepWrapped = wrapAngleStepNotes(
                measure,
                column.halfStepNotes,
                innerWidth);

            for (let k = 0; k < halfStepWrapped.length; k++) {
                halfStepNoteLines.push(halfStepWrapped[k]);
            }

            halfHeight += halfStepNoteLines.length * ANALYSIS_ANGLE_NOTE_LINE_HEIGHT;

            // 合并卡片：半边链下方画一行「目标半边 = 角 1 + 角 2」小字。
            if (column.isHalfMerged && column.halfTargetLine !== "") {
                const halfTargetWrapped = wrapAnalysisText(
                    measure,
                    column.halfTargetLine,
                    ANALYSIS_ANGLE_NOTE_FONT,
                    innerWidth,
                    false);

                for (let k = 0; k < halfTargetWrapped.length; k++) {
                    halfTargetLines.push(halfTargetWrapped[k]);
                }

                halfHeight += halfTargetLines.length * ANALYSIS_ANGLE_NOTE_LINE_HEIGHT;
            }

            if (!column.halfIsComplete) {
                const halfStatusText = column.halfStatusText || "该半边工序尚未完全验证";

                const halfStatusWrapped = wrapAnalysisText(
                    measure,
                    halfStatusText,
                    ANALYSIS_ANGLE_STATUS_FONT,
                    innerWidth,
                    false);

                for (let k = 0; k < halfStatusWrapped.length; k++) {
                    halfStatusLines.push(halfStatusWrapped[k]);
                }

                halfHeight += halfStatusLines.length * ANALYSIS_ANGLE_STATUS_LINE_HEIGHT;

                if (column.halfNote !== "") {
                    const halfNoteWrapped = wrapAnalysisText(
                        measure,
                        column.halfNote,
                        ANALYSIS_ANGLE_NOTE_FONT,
                        innerWidth,
                        false);

                    for (let k = 0; k < halfNoteWrapped.length; k++) {
                        halfNoteLines.push(halfNoteWrapped[k]);
                    }

                    halfHeight += halfNoteLines.length * ANALYSIS_ANGLE_NOTE_LINE_HEIGHT;
                }

                if (column.halfLimitations.length > 0) {
                    const halfLimitTitleWrapped = wrapAnalysisText(
                        measure,
                        "限制与前提",
                        ANALYSIS_ANGLE_NOTE_FONT,
                        innerWidth,
                        false);

                    for (let k = 0; k < halfLimitTitleWrapped.length; k++) {
                        halfLimitTitleLines.push(halfLimitTitleWrapped[k]);
                    }

                    halfHeight +=
                        halfLimitTitleLines.length * ANALYSIS_ANGLE_NOTE_LINE_HEIGHT;

                    for (let k = 0; k < column.halfLimitations.length; k++) {
                        const halfLimitWrapped = wrapAnalysisText(
                            measure,
                            "· " + column.halfLimitations[k],
                            ANALYSIS_ANGLE_NOTE_FONT,
                            innerWidth,
                            false);

                        for (let n = 0; n < halfLimitWrapped.length; n++) {
                            halfLimitLines.push(halfLimitWrapped[n]);
                        }

                        halfHeight +=
                            halfLimitWrapped.length * ANALYSIS_ANGLE_NOTE_LINE_HEIGHT;
                    }
                }
            }
        }

        if (column.isHalfMerged) {
            /*
             * 半边合并卡片：主体只有 Half.Steps 的节点链 + 目标半边小字，
             * 没有单列主链、Note 步骤与造塔子配方。
             */
            bodyHeight = halfHeight;
        }
        else if (column.isSimple) {
            const simpleText = column.simpleText || "最高晶体连续触地，无需工序";

            const wrapped = wrapAnalysisText(
                measure,
                simpleText,
                ANALYSIS_ANGLE_BODY_FONT,
                innerWidth,
                false);

            for (let k = 0; k < wrapped.length; k++) {
                simpleLines.push(wrapped[k]);
            }

            bodyHeight =
                simpleLines.length * ANALYSIS_ANGLE_BODY_LINE_HEIGHT +
                halfHeight;
        }
        else {
            if (column.graph) {
                graph = column.graph;
                graphHeight = Number(graph.height) || 0;
                bodyHeight += graphHeight + ANALYSIS_ANGLE_GRAPH_GAP;
            }

            // 说明步骤（Note）不画节点，只按小字行追加在节点链下方。
            bodyHeight += stepNoteLines.length * ANALYSIS_ANGLE_NOTE_LINE_HEIGHT;

            // 半边工序的步骤链画在主链之后、子配方步骤名之前，与页面卡片顺序一致。
            bodyHeight += halfHeight;

            // 子配方步骤名跟在节点链之后，无论工序是否已验证都画。
            bodyHeight += subRecipeLines.length * ANALYSIS_ANGLE_SUBRECIPE_LINE_HEIGHT;

            if (!column.isComplete) {
                const statusText = column.statusText || "该列工序尚未完全验证";

                const statusWrapped = wrapAnalysisText(
                    measure,
                    statusText,
                    ANALYSIS_ANGLE_STATUS_FONT,
                    innerWidth,
                    false);

                for (let k = 0; k < statusWrapped.length; k++) {
                    statusLines.push(statusWrapped[k]);
                }

                bodyHeight += statusLines.length * ANALYSIS_ANGLE_STATUS_LINE_HEIGHT;

                if (column.note !== "") {
                    const noteWrapped = wrapAnalysisText(
                        measure,
                        column.note,
                        ANALYSIS_ANGLE_NOTE_FONT,
                        innerWidth,
                        false);

                    for (let k = 0; k < noteWrapped.length; k++) {
                        noteLines.push(noteWrapped[k]);
                    }

                    bodyHeight += noteLines.length * ANALYSIS_ANGLE_NOTE_LINE_HEIGHT;
                }

                if (column.limitations.length > 0) {
                    const titleWrapped = wrapAnalysisText(
                        measure,
                        "限制与前提",
                        ANALYSIS_ANGLE_NOTE_FONT,
                        innerWidth,
                        false);

                    for (let k = 0; k < titleWrapped.length; k++) {
                        limitationTitleLines.push(titleWrapped[k]);
                    }

                    bodyHeight += limitationTitleLines.length * ANALYSIS_ANGLE_NOTE_LINE_HEIGHT;

                    for (let k = 0; k < column.limitations.length; k++) {
                        const limitationWrapped = wrapAnalysisText(
                            measure,
                            "· " + column.limitations[k],
                            ANALYSIS_ANGLE_NOTE_FONT,
                            innerWidth,
                            false);

                        for (let n = 0; n < limitationWrapped.length; n++) {
                            limitationLines.push(limitationWrapped[n]);
                        }

                        bodyHeight += limitationWrapped.length * ANALYSIS_ANGLE_NOTE_LINE_HEIGHT;
                    }
                }
            }
        }

        const cardHeight =
            ANALYSIS_ANGLE_CARD_PADDING * 2 +
            headerLines.length * ANALYSIS_ANGLE_TITLE_LINE_HEIGHT +
            bodyHeight;

        cards.push({
            headerLines: headerLines,
            isHalfMerged: column.isHalfMerged,
            isSimple: column.isSimple,
            isComplete: column.isComplete,
            simpleLines: simpleLines,
            statusLines: statusLines,
            noteLines: noteLines,
            stepNoteLines: stepNoteLines,
            limitationTitleLines: limitationTitleLines,
            limitationLines: limitationLines,
            subRecipeLines: subRecipeLines,
            graph: graph,
            graphHeight: graphHeight,
            halfTitleLines: halfTitleLines,
            halfSubtitleLines: halfSubtitleLines,
            halfTargetLines: halfTargetLines,
            halfStatusLines: halfStatusLines,
            halfNoteLines: halfNoteLines,
            halfStepNoteLines: halfStepNoteLines,
            halfLimitTitleLines: halfLimitTitleLines,
            halfLimitLines: halfLimitLines,
            halfGraph: halfGraph,
            halfGraphHeight: halfGraphHeight,
            halfIsComplete: column.halfIsComplete,
            height: cardHeight
        });

        totalHeight += cardHeight;

        if (i < columns.length - 1) {
            totalHeight += ANALYSIS_ANGLE_CARD_GAP;
        }
    }

    return {
        height: totalHeight,
        cards: cards,
        cardWidth: cardWidth,
        innerWidth: innerWidth
    };
}

/*
 * 画角工序卡片：浅色卡片 + 标题 + 内容。
 * 节点链直接复用 drawAnalysisPathGraph，保证与页面、交换工序同一套配色与 30px 预览。
 * 返回整组卡片的下边界，供板块分隔线定位。
 */
function drawAnalysisAngleColumns(ctx, layout, left, top, cardWidth) {
    if (!layout || !Array.isArray(layout.cards) || layout.cards.length === 0) {
        return top;
    }

    let cardTop = top;

    for (let i = 0; i < layout.cards.length; i++) {
        const card = layout.cards[i];

        ctx.save();
        ctx.fillStyle = card.isHalfMerged ? "#FAF7FF" : "#FBFAFE";
        ctx.strokeStyle = card.isHalfMerged ? "#B9A9EE" : "#E6E2F2";
        ctx.lineWidth = 1;
        ctx.beginPath();
        ctx.roundRect(left, cardTop, cardWidth, card.height, 10);
        ctx.fill();
        ctx.stroke();
        ctx.restore();

        const innerLeft = left + ANALYSIS_ANGLE_CARD_PADDING;

        let cursorY = cardTop + ANALYSIS_ANGLE_CARD_PADDING;

        ctx.font = ANALYSIS_ANGLE_TITLE_FONT;
        ctx.fillStyle = ANALYSIS_ANGLE_TITLE_COLOR;
        ctx.textAlign = "left";
        ctx.textBaseline = "top";

        for (let j = 0; j < card.headerLines.length; j++) {
            ctx.fillText(card.headerLines[j], innerLeft, cursorY);
            cursorY += ANALYSIS_ANGLE_TITLE_LINE_HEIGHT;
        }

        if (card.isHalfMerged) {
            // 半边合并卡片：标题 + 副标题 + Half.Steps 节点链 + 目标半边小字。
            cursorY = drawAnalysisAngleHalf(ctx, card, innerLeft, cursorY);
        }
        else if (card.isSimple) {
            ctx.font = ANALYSIS_ANGLE_BODY_FONT;
            ctx.fillStyle = ANALYSIS_ANGLE_SIMPLE_COLOR;

            for (let j = 0; j < card.simpleLines.length; j++) {
                ctx.fillText(card.simpleLines[j], innerLeft, cursorY);
                cursorY += ANALYSIS_ANGLE_BODY_LINE_HEIGHT;
            }

            // 简单角也可能带半边工序：说明之后照样画半边区块。
            cursorY = drawAnalysisAngleHalf(ctx, card, innerLeft, cursorY);
        }
        else {
            if (card.graph) {
                drawAnalysisPathGraph(ctx, card.graph, innerLeft, cursorY);
                cursorY += card.graphHeight + ANALYSIS_ANGLE_GRAPH_GAP;
            }

            // Note 步骤只在节点链下方画一行小字，不画节点。
            if (card.stepNoteLines.length > 0) {
                ctx.font = ANALYSIS_ANGLE_NOTE_FONT;
                ctx.fillStyle = ANALYSIS_ANGLE_NOTE_COLOR;
                ctx.textAlign = "left";
                ctx.textBaseline = "top";

                for (let j = 0; j < card.stepNoteLines.length; j++) {
                    ctx.fillText(card.stepNoteLines[j], innerLeft, cursorY);
                    cursorY += ANALYSIS_ANGLE_NOTE_LINE_HEIGHT;
                }
            }

            // 半边工序的步骤链紧跟在主链下方，与页面卡片顺序一致。
            cursorY = drawAnalysisAngleHalf(ctx, card, innerLeft, cursorY);

            if (card.subRecipeLines.length > 0) {
                ctx.font = ANALYSIS_ANGLE_SUBRECIPE_FONT;
                ctx.fillStyle = ANALYSIS_ANGLE_SUBRECIPE_COLOR;
                ctx.textAlign = "left";
                ctx.textBaseline = "top";

                for (let j = 0; j < card.subRecipeLines.length; j++) {
                    ctx.fillText(card.subRecipeLines[j], innerLeft, cursorY);
                    cursorY += ANALYSIS_ANGLE_SUBRECIPE_LINE_HEIGHT;
                }
            }

            if (!card.isComplete) {
                ctx.textAlign = "left";
                ctx.textBaseline = "top";

                if (card.statusLines.length > 0) {
                    ctx.font = ANALYSIS_ANGLE_STATUS_FONT;
                    ctx.fillStyle = ANALYSIS_ANGLE_STATUS_COLOR;

                    for (let j = 0; j < card.statusLines.length; j++) {
                        ctx.fillText(card.statusLines[j], innerLeft, cursorY);
                        cursorY += ANALYSIS_ANGLE_STATUS_LINE_HEIGHT;
                    }
                }

                if (card.noteLines.length > 0) {
                    ctx.font = ANALYSIS_ANGLE_NOTE_FONT;
                    ctx.fillStyle = ANALYSIS_ANGLE_NOTE_COLOR;

                    for (let j = 0; j < card.noteLines.length; j++) {
                        ctx.fillText(card.noteLines[j], innerLeft, cursorY);
                        cursorY += ANALYSIS_ANGLE_NOTE_LINE_HEIGHT;
                    }
                }

                if (card.limitationTitleLines.length > 0) {
                    ctx.font = '700 12px "Microsoft YaHei", "Noto Sans SC", sans-serif';
                    ctx.fillStyle = ANALYSIS_ANGLE_NOTE_COLOR;

                    for (let j = 0; j < card.limitationTitleLines.length; j++) {
                        ctx.fillText(card.limitationTitleLines[j], innerLeft, cursorY);
                        cursorY += ANALYSIS_ANGLE_NOTE_LINE_HEIGHT;
                    }
                }

                if (card.limitationLines.length > 0) {
                    ctx.font = ANALYSIS_ANGLE_NOTE_FONT;
                    ctx.fillStyle = ANALYSIS_ANGLE_NOTE_COLOR;

                    for (let j = 0; j < card.limitationLines.length; j++) {
                        ctx.fillText(card.limitationLines[j], innerLeft, cursorY);
                        cursorY += ANALYSIS_ANGLE_NOTE_LINE_HEIGHT;
                    }
                }
            }
        }

        cardTop += card.height + ANALYSIS_ANGLE_CARD_GAP;
    }

    return top + layout.height;
}

/*
 * 画角卡片里的「半边工序」区块：紫色小标题（含全部配对列）+ 步骤节点链
 * + 未完成时的「该半边工序尚未完全验证」与 Note / 限制小字。
 *
 * 节点链复用 drawAnalysisPathGraph，与主链、交换工序同一套配色与 30px 预览。
 * 返回画完后的纵坐标；这一列没有半边工序时原样返回。
 */
function drawAnalysisAngleHalf(ctx, card, left, top) {
    if (!card) {
        return top;
    }

    const hasHeading =
        (Array.isArray(card.halfTitleLines) && card.halfTitleLines.length > 0) ||
        (Array.isArray(card.halfSubtitleLines) && card.halfSubtitleLines.length > 0);

    if (!hasHeading) {
        return top;
    }

    // 合并卡片的标题已经单独占一行，副标题紧贴其下；旧版半边区块保留顶部间距。
    let cursorY = card.isHalfMerged
        ? top
        : top + ANALYSIS_ANGLE_HALF_GAP;

    ctx.textAlign = "left";
    ctx.textBaseline = "top";
    ctx.font = ANALYSIS_ANGLE_HALF_FONT;
    ctx.fillStyle = ANALYSIS_ANGLE_HALF_COLOR;

    if (card.isHalfMerged) {
        for (let j = 0; j < card.halfSubtitleLines.length; j++) {
            ctx.fillText(card.halfSubtitleLines[j], left, cursorY);
            cursorY += ANALYSIS_ANGLE_HALF_LINE_HEIGHT;
        }
    }
    else {
        for (let j = 0; j < card.halfTitleLines.length; j++) {
            ctx.fillText(card.halfTitleLines[j], left, cursorY);
            cursorY += ANALYSIS_ANGLE_HALF_LINE_HEIGHT;
        }
    }

    if (card.halfGraph) {
        drawAnalysisPathGraph(ctx, card.halfGraph, left, cursorY);
        cursorY += card.halfGraphHeight + ANALYSIS_ANGLE_GRAPH_GAP;
    }

    // 半边链的 Note 步骤同样只在链下方画一行小字，不画节点。
    if (card.halfStepNoteLines.length > 0) {
        ctx.font = ANALYSIS_ANGLE_NOTE_FONT;
        ctx.fillStyle = ANALYSIS_ANGLE_NOTE_COLOR;
        ctx.textAlign = "left";
        ctx.textBaseline = "top";

        for (let j = 0; j < card.halfStepNoteLines.length; j++) {
            ctx.fillText(card.halfStepNoteLines[j], left, cursorY);
            cursorY += ANALYSIS_ANGLE_NOTE_LINE_HEIGHT;
        }
    }

    // 合并卡片：目标半边 = 角 1 + 角 2。
    if (card.isHalfMerged &&
        Array.isArray(card.halfTargetLines) &&
        card.halfTargetLines.length > 0) {
        ctx.font = ANALYSIS_ANGLE_NOTE_FONT;
        ctx.fillStyle = ANALYSIS_ANGLE_NOTE_COLOR;
        ctx.textAlign = "left";
        ctx.textBaseline = "top";

        for (let j = 0; j < card.halfTargetLines.length; j++) {
            ctx.fillText(card.halfTargetLines[j], left, cursorY);
            cursorY += ANALYSIS_ANGLE_NOTE_LINE_HEIGHT;
        }
    }

    if (!card.halfIsComplete) {
        if (card.halfStatusLines.length > 0) {
            ctx.font = ANALYSIS_ANGLE_STATUS_FONT;
            ctx.fillStyle = ANALYSIS_ANGLE_STATUS_COLOR;

            for (let j = 0; j < card.halfStatusLines.length; j++) {
                ctx.fillText(card.halfStatusLines[j], left, cursorY);
                cursorY += ANALYSIS_ANGLE_STATUS_LINE_HEIGHT;
            }
        }

        if (card.halfNoteLines.length > 0) {
            ctx.font = ANALYSIS_ANGLE_NOTE_FONT;
            ctx.fillStyle = ANALYSIS_ANGLE_NOTE_COLOR;

            for (let j = 0; j < card.halfNoteLines.length; j++) {
                ctx.fillText(card.halfNoteLines[j], left, cursorY);
                cursorY += ANALYSIS_ANGLE_NOTE_LINE_HEIGHT;
            }
        }

        if (card.halfLimitTitleLines.length > 0) {
            ctx.font = '700 12px "Microsoft YaHei", "Noto Sans SC", sans-serif';
            ctx.fillStyle = ANALYSIS_ANGLE_NOTE_COLOR;

            for (let j = 0; j < card.halfLimitTitleLines.length; j++) {
                ctx.fillText(card.halfLimitTitleLines[j], left, cursorY);
                cursorY += ANALYSIS_ANGLE_NOTE_LINE_HEIGHT;
            }
        }

        if (card.halfLimitLines.length > 0) {
            ctx.font = ANALYSIS_ANGLE_NOTE_FONT;
            ctx.fillStyle = ANALYSIS_ANGLE_NOTE_COLOR;

            for (let j = 0; j < card.halfLimitLines.length; j++) {
                ctx.fillText(card.halfLimitLines[j], left, cursorY);
                cursorY += ANALYSIS_ANGLE_NOTE_LINE_HEIGHT;
            }
        }
    }

    return cursorY;
}

/* ==================== 分析页：三层工序卡片（导出） ==================== */

/*
 * 与页面同一份 WorkOrderCardPresentation：
 * 层 = 交换工序 → 半边工序 → 角工序；层内卡片横向排列（每行最多两张）。
 * 卡 = 标题 + 输入 + 前态 + 可见步骤 + 输出。
 * 前态固定画在输入之后、步骤之前（v4 半边卡 = 拆柱后（跌落前），角卡 = 工序起点）。
 * 未验证的卡只画红色警示和 Note，不画输入链（C# 已经把 Inputs 清空）。
 * 旧版 B 类·碎晶半边卡（历史数据）照常绘制，只加虚线降级边框。
 * 所有竖式图固定 30px 单元格、1:1 绘制；图形宽时整张导出图随之变宽。
 */
const ANALYSIS_WORK_ORDER_CARD_PADDING = 12;

/*
 * 导出的卡片宽度：三张 8 列步骤节点（3 × 256 + 2 × 12 = 792）
 * 加左右内边距后约 816，取 820 让「交换 → 拆柱 → 跌落」这类三步链
 * 在导出图里保持一排，卡片本身不因窄而被迫叠高。
 */
const ANALYSIS_WORK_ORDER_CARD_WIDTH = 820;

const ANALYSIS_WORK_ORDER_CARD_GAP = 12;

const ANALYSIS_WORK_ORDER_LAYER_GAP = 14;

const ANALYSIS_WORK_ORDER_CELL = 30;

const ANALYSIS_WORK_ORDER_LAYER_FONT = '700 14px "Microsoft YaHei", "Noto Sans SC", sans-serif';

const ANALYSIS_WORK_ORDER_LAYER_LINE_HEIGHT = 22;

const ANALYSIS_WORK_ORDER_TITLE_FONT = '700 15px "Microsoft YaHei", "Noto Sans SC", sans-serif';

const ANALYSIS_WORK_ORDER_TITLE_LINE_HEIGHT = 22;

const ANALYSIS_WORK_ORDER_LABEL_FONT = '700 12px "Microsoft YaHei", "Noto Sans SC", sans-serif';

const ANALYSIS_WORK_ORDER_LABEL_LINE_HEIGHT = 18;

const ANALYSIS_WORK_ORDER_NOTE_FONT = '400 12px "Microsoft YaHei", "Noto Sans SC", sans-serif';

const ANALYSIS_WORK_ORDER_NOTE_LINE_HEIGHT = 17;

const ANALYSIS_WORK_ORDER_ITEM_GAP = 12;

const ANALYSIS_WORK_ORDER_TITLE_COLOR = "#4527A0";

const ANALYSIS_WORK_ORDER_NOTE_COLOR = "#6B6B76";

const ANALYSIS_WORK_ORDER_STATUS_COLOR = "#C62828";

const ANALYSIS_WORK_ORDER_OK_COLOR = "#2E7D32";

const ANALYSIS_WORK_ORDER_ACCENT_COLOR = "#512BD4";

/* 归一化一张卡片里的竖式图；结构不完整时返回 null。 */
function normalizeWorkOrderShapeState(raw) {
    if (!raw ||
        typeof raw !== "object" ||
        !Array.isArray(raw.cells) ||
        !(Number(raw.columns) > 0) ||
        !(Number(raw.rows) > 0)) {
        return null;
    }

    return raw;
}

/* 归一化导出的三层卡片；空层 / 空卡直接跳过。 */
function normalizeWorkOrderLayers(rawLayers) {
    if (!Array.isArray(rawLayers)) {
        return [];
    }

    const layers = [];

    for (let i = 0; i < rawLayers.length; i++) {
        const rawLayer = rawLayers[i];

        if (!rawLayer || typeof rawLayer !== "object") {
            continue;
        }

        const rawCards = Array.isArray(rawLayer.cards) ? rawLayer.cards : [];
        const cards = [];

        for (let j = 0; j < rawCards.length; j++) {
            const raw = rawCards[j];

            if (!raw || typeof raw !== "object") {
                continue;
            }

            const output = normalizeWorkOrderShapeState(raw.output);

            if (!output) {
                continue;
            }

            const inputs = [];
            const rawInputs = Array.isArray(raw.inputs) ? raw.inputs : [];

            for (let k = 0; k < rawInputs.length; k++) {
                const rawInput = rawInputs[k];

                if (!rawInput || typeof rawInput !== "object") {
                    continue;
                }

                const state = normalizeWorkOrderShapeState(rawInput.state);

                if (!state) {
                    continue;
                }

                inputs.push({
                    title: rawInput.title === null || rawInput.title === undefined
                        ? ""
                        : String(rawInput.title),
                    state: state
                });
            }

            const steps = [];
            const rawSteps = Array.isArray(raw.steps) ? raw.steps : [];

            for (let k = 0; k < rawSteps.length; k++) {
                const rawStep = rawSteps[k];

                if (!rawStep || typeof rawStep !== "object") {
                    continue;
                }

                const state = normalizeWorkOrderShapeState(rawStep.state);

                if (!state) {
                    continue;
                }

                steps.push({
                    operation: rawStep.operation === null || rawStep.operation === undefined
                        ? ""
                        : String(rawStep.operation),
                    state: state
                });
            }

            cards.push({
                title: raw.title === null || raw.title === undefined ? "" : String(raw.title),
                kindText: raw.kindText === null || raw.kindText === undefined ? "" : String(raw.kindText),
                modeText: raw.modeText === null || raw.modeText === undefined ? "" : String(raw.modeText),
                verified: !!raw.verified,
                note: raw.note === null || raw.note === undefined ? "" : String(raw.note),
                isCorner: !!raw.isCorner,
                isLegacyHalf: !!raw.isLegacyHalf,
                outputCaption: raw.outputCaption === null || raw.outputCaption === undefined
                    ? ""
                    : String(raw.outputCaption),
                cornerCaption: raw.cornerCaption === null || raw.cornerCaption === undefined
                    ? ""
                    : String(raw.cornerCaption),
                preStateTitle: raw.preStateTitle === null || raw.preStateTitle === undefined
                    ? ""
                    : String(raw.preStateTitle),
                preState: normalizeWorkOrderShapeState(raw.preState),
                output: output,
                inputs: inputs,
                steps: steps
            });
        }

        if (cards.length === 0) {
            continue;
        }

        layers.push({
            title: rawLayer.title === null || rawLayer.title === undefined
                ? ""
                : String(rawLayer.title),
            cards: cards
        });
    }

    return layers;
}

/*
 * 一张卡的最小导出宽度：默认 820；遇到比卡内可用宽度还大的竖式图时，
 * 按「图形宽 + 左右内边距 + 24」撑宽，避免图形被裁掉。
 */
function workOrderCardWidth(layers) {
    let width = ANALYSIS_WORK_ORDER_CARD_WIDTH;

    for (let i = 0; i < layers.length; i++) {
        const cards = layers[i].cards;

        for (let j = 0; j < cards.length; j++) {
            const card = cards[j];
            const states = [card.output]
                .concat(card.preState ? [card.preState] : [])
                .concat(card.inputs.map(function (input) { return input.state; }))
                .concat(card.steps.map(function (step) { return step.state; }));

            for (let k = 0; k < states.length; k++) {
                width = Math.max(
                    width,
                    Number(states[k].columns) * ANALYSIS_WORK_ORDER_CELL +
                    ANALYSIS_WORK_ORDER_CARD_PADDING * 2 +
                    24);
            }
        }
    }

    return width;
}

/*
 * 卡片板块需要的导出宽度：层内卡片横向排列，每行最多两张，
 * 因此按「两张卡 + 间距」计算；只有一张卡的层仍按单张宽度。
 * 导出图的最小宽度仍是 720（见 MIN_CONTENT_WIDTH）。
 */
function workOrderCardsContentWidth(rawLayers) {
    const layers = normalizeWorkOrderLayers(rawLayers);

    if (layers.length === 0) {
        return 0;
    }

    const cardWidth = workOrderCardWidth(layers);
    let hasMultipleCards = false;

    for (let i = 0; i < layers.length; i++) {
        if (layers[i].cards.length > 1) {
            hasMultipleCards = true;
            break;
        }
    }

    return hasMultipleCards
        ? cardWidth * 2 + ANALYSIS_WORK_ORDER_CARD_GAP
        : cardWidth;
}

/*
 * 输入 / 步骤的流式格子：固定 30px 单元格，按可用宽度自动换行。
 * 返回每行的 item（含相对 x）与整块高度，布局和绘制共用同一份数据。
 */
function layoutWorkOrderShapeGrid(measure, items, innerWidth, options) {
    const opts = options || {};
    const padding = opts.padding === undefined ? 8 : opts.padding;
    const labelFont = opts.labelFont || ANALYSIS_WORK_ORDER_NOTE_FONT;
    const labelLineHeight = opts.labelLineHeight || ANALYSIS_WORK_ORDER_NOTE_LINE_HEIGHT;
    const gap = opts.gap === undefined ? ANALYSIS_WORK_ORDER_ITEM_GAP : opts.gap;

    const rows = [];
    let row = null;

    for (let i = 0; i < items.length; i++) {
        const item = items[i];
        const shapeWidth = Number(item.state.columns) * ANALYSIS_WORK_ORDER_CELL;
        const shapeHeight = Number(item.state.rows) * ANALYSIS_WORK_ORDER_CELL;
        const labelLines = wrapAnalysisText(
            measure,
            item.label || "",
            labelFont,
            Math.max(80, shapeWidth),
            false);
        const itemWidth = Math.max(shapeWidth + padding * 2, 92);
        const itemHeight =
            padding * 2 +
            labelLines.length * labelLineHeight +
            4 +
            shapeHeight;

        if (!row ||
            (row.items.length > 0 && row.width + gap + itemWidth > innerWidth)) {
            row = { items: [], width: 0, height: 0 };
            rows.push(row);
        }

        const x = row.items.length === 0 ? 0 : row.width + gap;

        row.items.push({
            labelLines: labelLines,
            state: item.state,
            operation: item.operation || "",
            shapeWidth: shapeWidth,
            shapeHeight: shapeHeight,
            itemWidth: itemWidth,
            itemHeight: itemHeight,
            x: x
        });

        row.width = x + itemWidth;
        row.height = Math.max(row.height, itemHeight);
    }

    let height = 0;

    for (let i = 0; i < rows.length; i++) {
        height += rows[i].height + (i > 0 ? 10 : 0);
    }

    return {
        rows: rows,
        height: height,
        padding: padding,
        gap: gap,
        labelFont: labelFont,
        labelLineHeight: labelLineHeight
    };
}

/* 前态小节标题：和页面的 PreStateSectionTitle 完全一致。 */
function workOrderPreStateHeading(title) {
    if (!title || title === "前态") {
        return "前态";
    }

    return "前态 · " + title;
}

/* 一张卡的布局：标题 / 警示 / 输入 / 前态 / 可见步骤 / 输出。 */
function layoutWorkOrderCard(measure, card, innerWidth) {
    const headerText = [card.title, card.kindText, card.modeText]
        .filter(function (part) { return part !== ""; })
        .join(" · ");

    const headerLines = wrapAnalysisText(
        measure,
        headerText,
        ANALYSIS_WORK_ORDER_TITLE_FONT,
        Math.max(80, innerWidth - 72),
        false);

    let noteLines = [];

    if (!card.verified) {
        noteLines = wrapAnalysisText(
            measure,
            card.note || "未通过真实回放。",
            ANALYSIS_WORK_ORDER_NOTE_FONT,
            Math.max(80, innerWidth - 20),
            false);
    }

    let inputs = null;

    if (card.verified && card.inputs.length > 0) {
        inputs = {
            headingLines: wrapAnalysisText(
                measure,
                "输入（上一层卡产物）",
                ANALYSIS_WORK_ORDER_LABEL_FONT,
                innerWidth,
                false),
            grid: layoutWorkOrderShapeGrid(
                measure,
                card.inputs.map(function (input) {
                    return { label: input.title, state: input.state };
                }),
                innerWidth)
        };
    }

    let steps = null;
    let emptyLines = [];

    /*
     * 前态：输入之后、步骤之前。
     * 单独的一个图形（30px 单元格）+ 标题，用虚线紫框绘制，区别于实线框的输入。
     */
    let preState = null;

    if (card.preState) {
        const headingLines = wrapAnalysisText(
            measure,
            workOrderPreStateHeading(card.preStateTitle),
            ANALYSIS_WORK_ORDER_LABEL_FONT,
            innerWidth,
            false);
        const shapeWidth = Number(card.preState.columns) * ANALYSIS_WORK_ORDER_CELL;
        const shapeHeight = Number(card.preState.rows) * ANALYSIS_WORK_ORDER_CELL;

        preState = {
            headingLines: headingLines,
            state: card.preState,
            shapeWidth: shapeWidth,
            shapeHeight: shapeHeight,
            height:
                headingLines.length * ANALYSIS_WORK_ORDER_LABEL_LINE_HEIGHT +
                shapeHeight +
                16
        };
    }

    if (card.steps.length > 0) {
        steps = {
            headingLines: wrapAnalysisText(
                measure,
                "可见步骤（" + card.steps.length + " 步）",
                ANALYSIS_WORK_ORDER_LABEL_FONT,
                innerWidth,
                false),
            grid: layoutWorkOrderShapeGrid(
                measure,
                card.steps.map(function (step) {
                    return { label: step.operation, state: step.state, operation: step.operation };
                }),
                innerWidth,
                {
                    padding: 8,
                    labelFont: '600 11px "Microsoft YaHei", "Noto Sans SC", sans-serif',
                    labelLineHeight: 15
                })
        };
    }
    else if (card.verified) {
        emptyLines = wrapAnalysisText(
            measure,
            "没有可见步骤：旋转 / 废料 / 纯支撑交接等结构步骤已隐藏。",
            ANALYSIS_WORK_ORDER_NOTE_FONT,
            innerWidth,
            false);
    }

    const outputHeading = card.outputCaption === ""
        ? "输出"
        : "输出 · " + card.outputCaption;

    const outputHeadingLines = wrapAnalysisText(
        measure,
        outputHeading,
        ANALYSIS_WORK_ORDER_LABEL_FONT,
        innerWidth,
        false);

    const outputShapeWidth = Number(card.output.columns) * ANALYSIS_WORK_ORDER_CELL;
    const outputShapeHeight = Number(card.output.rows) * ANALYSIS_WORK_ORDER_CELL;

    const cornerLines = card.isCorner && card.cornerCaption !== ""
        ? wrapAnalysisText(
            measure,
            card.cornerCaption,
            ANALYSIS_WORK_ORDER_NOTE_FONT,
            innerWidth,
            false)
        : [];

    let height =
        ANALYSIS_WORK_ORDER_CARD_PADDING * 2 +
        headerLines.length * ANALYSIS_WORK_ORDER_TITLE_LINE_HEIGHT;

    if (noteLines.length > 0) {
        height +=
            10 +
            8 +
            noteLines.length * ANALYSIS_WORK_ORDER_NOTE_LINE_HEIGHT +
            8;
    }

    if (inputs) {
        height +=
            12 +
            inputs.headingLines.length * ANALYSIS_WORK_ORDER_LABEL_LINE_HEIGHT +
            inputs.grid.height;
    }

    if (preState) {
        height += 12 + preState.height;
    }

    if (steps) {
        height +=
            12 +
            steps.headingLines.length * ANALYSIS_WORK_ORDER_LABEL_LINE_HEIGHT +
            steps.grid.height;
    }
    else if (emptyLines.length > 0) {
        height +=
            12 +
            emptyLines.length * ANALYSIS_WORK_ORDER_NOTE_LINE_HEIGHT;
    }

    height +=
        12 +
        outputHeadingLines.length * ANALYSIS_WORK_ORDER_LABEL_LINE_HEIGHT +
        outputShapeHeight + 16;

    if (cornerLines.length > 0) {
        height +=
            4 +
            cornerLines.length * ANALYSIS_WORK_ORDER_NOTE_LINE_HEIGHT;
    }

    return {
        verified: card.verified,
        isLegacyHalf: card.isLegacyHalf,
        output: card.output,
        headerLines: headerLines,
        noteLines: noteLines,
        inputs: inputs,
        preState: preState,
        steps: steps,
        emptyLines: emptyLines,
        outputHeadingLines: outputHeadingLines,
        outputShapeWidth: outputShapeWidth,
        outputShapeHeight: outputShapeHeight,
        cornerLines: cornerLines,
        height: height
    };
}

/*
 * 三层卡片的整体排版：层标题横跨整行，层内卡片横向成行，每行最多两张。
 * 卡片宽度固定（默认 820），导出图宽度由 workOrderCardsContentWidth 撑开；
 * 行高取该行最高的一张卡，下一行从这一行的底部继续。
 * 没有卡片时返回 null，调用方继续按普通文本板块绘制。
 */
function layoutAnalysisWorkOrderLayers(measure, rawLayers, maxWidth) {
    const layers = normalizeWorkOrderLayers(rawLayers);

    if (layers.length === 0) {
        return null;
    }

    const cardWidth = Math.max(160, workOrderCardWidth(layers));
    const innerWidth = Math.max(80, cardWidth - ANALYSIS_WORK_ORDER_CARD_PADDING * 2);
    const availableWidth = Math.max(cardWidth, Number(maxWidth) || cardWidth);

    // 与页面一致：一行最多两张卡，宽度不够时按一列排。
    const perRow = Math.max(
        1,
        Math.min(
            2,
            Math.floor(
                (availableWidth + ANALYSIS_WORK_ORDER_CARD_GAP) /
                (cardWidth + ANALYSIS_WORK_ORDER_CARD_GAP))));

    const result = [];
    let totalHeight = 0;

    for (let i = 0; i < layers.length; i++) {
        const layer = layers[i];
        const title = layer.title + "（" + layer.cards.length + " 张卡）";

        // 层标题横跨整行，不按单张卡的宽度换行。
        const titleLines = wrapAnalysisText(
            measure,
            title,
            ANALYSIS_WORK_ORDER_LAYER_FONT,
            availableWidth,
            false);

        const cards = [];

        for (let j = 0; j < layer.cards.length; j++) {
            cards.push(layoutWorkOrderCard(measure, layer.cards[j], innerWidth));
        }

        // 按 perRow 分行；行高 = 该行最高卡片的高度。
        const rows = [];
        let layerHeight =
            titleLines.length * ANALYSIS_WORK_ORDER_LAYER_LINE_HEIGHT +
            10;

        for (let j = 0; j < cards.length; j += perRow) {
            const rowCards = cards.slice(j, j + perRow);
            let rowHeight = 0;

            for (let k = 0; k < rowCards.length; k++) {
                rowHeight = Math.max(rowHeight, rowCards[k].height);
            }

            rows.push({
                cards: rowCards,
                height: rowHeight
            });

            layerHeight += rowHeight;

            if (j + perRow < cards.length) {
                layerHeight += ANALYSIS_WORK_ORDER_CARD_GAP;
            }
        }

        result.push({
            titleLines: titleLines,
            rows: rows,
            height: layerHeight
        });

        totalHeight += layerHeight;

        if (i < layers.length - 1) {
            totalHeight += ANALYSIS_WORK_ORDER_LAYER_GAP;
        }
    }

    return {
        layers: result,
        height: totalHeight,
        cardWidth: cardWidth,
        innerWidth: innerWidth,
        perRow: perRow
    };
}

/* 步骤名 → 边框 / 底色：与页面 angle-node 的配色保持一致。 */
function workOrderStepColors(operation) {
    switch (operation) {
        case "碎晶":
            return { fill: "#FFF1F1", stroke: "#C62828" };
        case "交换":
            return { fill: "#F7EBFA", stroke: "#8E24AA" };
        case "拆柱":
            return { fill: "#EEF1FC", stroke: "#3F51B5" };
        case "跌落":
            return { fill: "#E4F4F1", stroke: "#00695C" };
        case "顶破":
            return { fill: "#F2FBFB", stroke: "#0E7C86" };
        case "堆叠":
            return { fill: "#FFF8EE", stroke: "#B26A00" };
        default:
            return { fill: "#FFFFFF", stroke: "#D0D0D0" };
    }
}

/* 右上角验证标记：已验证绿色、未验证红色。 */
function drawWorkOrderVerifiedBadge(ctx, right, top, verified) {
    const text = verified ? "已验证" : "未验证";
    const font = '700 11px "Microsoft YaHei", "Noto Sans SC", sans-serif';

    ctx.save();
    ctx.font = font;

    const badgeWidth = Math.max(48, ctx.measureText(text).width + 16);
    const badgeHeight = 18;
    const badgeX = right - badgeWidth;

    ctx.fillStyle = verified ? "#EAF7EE" : "#FDEAEA";
    ctx.strokeStyle = verified ? "#B7DFC3" : "#E7B6B6";
    ctx.lineWidth = 1;
    ctx.beginPath();
    ctx.roundRect(badgeX, top, badgeWidth, badgeHeight, 9);
    ctx.fill();
    ctx.stroke();

    ctx.fillStyle = verified ? ANALYSIS_WORK_ORDER_OK_COLOR : ANALYSIS_WORK_ORDER_STATUS_COLOR;
    ctx.textAlign = "center";
    ctx.textBaseline = "middle";
    ctx.fillText(text, badgeX + badgeWidth / 2, top + badgeHeight / 2);

    ctx.restore();
}

/* 画输入 / 步骤的流式格子；返回画完后的纵坐标。 */
function drawWorkOrderShapeGrid(ctx, grid, left, top, isSteps) {
    if (!grid || !Array.isArray(grid.rows)) {
        return top;
    }

    let rowTop = top;

    for (let i = 0; i < grid.rows.length; i++) {
        const row = grid.rows[i];

        for (let j = 0; j < row.items.length; j++) {
            const item = row.items[j];
            const itemLeft = left + item.x;
            const colors = isSteps
                ? workOrderStepColors(item.operation)
                : { fill: "#FAF8FF", stroke: "#E6E2F2" };

            ctx.save();
            ctx.fillStyle = colors.fill;
            ctx.strokeStyle = colors.stroke;
            ctx.lineWidth = isSteps ? 2 : 1;
            ctx.beginPath();
            ctx.roundRect(itemLeft, rowTop, item.itemWidth, item.itemHeight, 8);
            ctx.fill();
            ctx.stroke();
            ctx.restore();

            ctx.font = grid.labelFont;
            ctx.fillStyle = isSteps ? "#4A3F72" : ANALYSIS_WORK_ORDER_NOTE_COLOR;
            ctx.textAlign = "left";
            ctx.textBaseline = "top";

            let labelY = rowTop + grid.padding;

            for (let k = 0; k < item.labelLines.length; k++) {
                ctx.fillText(item.labelLines[k], itemLeft + grid.padding, labelY);
                labelY += grid.labelLineHeight;
            }

            const shapeLeft =
                itemLeft + Math.max(
                    grid.padding,
                    (item.itemWidth - item.shapeWidth) / 2);
            const shapeTop =
                rowTop +
                grid.padding +
                item.labelLines.length * grid.labelLineHeight +
                4;

            window.shapeGrid.drawAnalysisShape(
                ctx,
                item.state,
                shapeLeft,
                shapeTop,
                ANALYSIS_WORK_ORDER_CELL,
                ANALYSIS_WORK_ORDER_CELL);
        }

        rowTop += row.height + 10;
    }

    return top + grid.height;
}

/* 画一张卡：标题 + 验证标记 / 警示 / 输入 / 前态 / 可见步骤 / 输出。 */
function drawAnalysisWorkOrderCard(ctx, card, left, top, width) {
    const padding = ANALYSIS_WORK_ORDER_CARD_PADDING;

    ctx.save();

    if (card.isLegacyHalf) {
        // 旧版 B 类·碎晶半边卡：虚线暖色边框，和当前卡区分开。
        ctx.fillStyle = "#FFFDF5";
        ctx.strokeStyle = "#D6C27A";
        ctx.setLineDash([7, 4]);
    }
    else {
        ctx.fillStyle = card.verified ? "#FCFBFF" : "#FFFAFA";
        ctx.strokeStyle = card.verified ? "#E6E2F2" : "#E7B6B6";
    }

    ctx.lineWidth = 1;
    ctx.beginPath();
    ctx.roundRect(left, top, width, card.height, 10);
    ctx.fill();
    ctx.stroke();
    ctx.restore();

    const innerLeft = left + padding;
    const innerWidth = width - padding * 2;
    let y = top + padding;

    ctx.font = ANALYSIS_WORK_ORDER_TITLE_FONT;
    ctx.fillStyle = ANALYSIS_WORK_ORDER_TITLE_COLOR;
    ctx.textAlign = "left";
    ctx.textBaseline = "top";

    for (let i = 0; i < card.headerLines.length; i++) {
        ctx.fillText(card.headerLines[i], innerLeft, y);
        y += ANALYSIS_WORK_ORDER_TITLE_LINE_HEIGHT;
    }

    drawWorkOrderVerifiedBadge(
        ctx,
        left + width - padding,
        top + padding - 1,
        card.verified);

    if (!card.verified && card.noteLines.length > 0) {
        y += 10;

        const boxHeight =
            8 +
            card.noteLines.length * ANALYSIS_WORK_ORDER_NOTE_LINE_HEIGHT +
            8;

        ctx.save();
        ctx.fillStyle = "#FDF6F6";
        ctx.strokeStyle = "#E7B6B6";
        ctx.lineWidth = 1;
        ctx.beginPath();
        ctx.roundRect(innerLeft, y, innerWidth, boxHeight, 6);
        ctx.fill();
        ctx.stroke();
        ctx.restore();

        // 左侧红色竖条，和页面的警示块一致。
        ctx.fillStyle = ANALYSIS_WORK_ORDER_STATUS_COLOR;
        ctx.fillRect(innerLeft, y, 3, boxHeight);

        ctx.font = ANALYSIS_WORK_ORDER_NOTE_FONT;
        ctx.fillStyle = "#5B5B66";
        ctx.textAlign = "left";
        ctx.textBaseline = "top";

        let noteY = y + 8;

        for (let i = 0; i < card.noteLines.length; i++) {
            ctx.fillText(card.noteLines[i], innerLeft + 10, noteY);
            noteY += ANALYSIS_WORK_ORDER_NOTE_LINE_HEIGHT;
        }

        y += boxHeight;
    }

    if (card.inputs) {
        y += 12;

        ctx.font = ANALYSIS_WORK_ORDER_LABEL_FONT;
        ctx.fillStyle = ANALYSIS_WORK_ORDER_TITLE_COLOR;
        ctx.textAlign = "left";
        ctx.textBaseline = "top";

        for (let i = 0; i < card.inputs.headingLines.length; i++) {
            ctx.fillText(card.inputs.headingLines[i], innerLeft, y);
            y += ANALYSIS_WORK_ORDER_LABEL_LINE_HEIGHT;
        }

        y = drawWorkOrderShapeGrid(ctx, card.inputs.grid, innerLeft, y, false);
    }

    // 前态：输入之后、步骤之前；虚线紫框 + 浅紫底，和实线框的输入区分开。
    if (card.preState) {
        y += 12;

        ctx.font = ANALYSIS_WORK_ORDER_LABEL_FONT;
        ctx.fillStyle = ANALYSIS_WORK_ORDER_TITLE_COLOR;
        ctx.textAlign = "left";
        ctx.textBaseline = "top";

        for (let i = 0; i < card.preState.headingLines.length; i++) {
            ctx.fillText(card.preState.headingLines[i], innerLeft, y);
            y += ANALYSIS_WORK_ORDER_LABEL_LINE_HEIGHT;
        }

        const preStateBoxWidth = card.preState.shapeWidth + 16;
        const preStateBoxHeight = card.preState.shapeHeight + 16;

        ctx.save();
        ctx.fillStyle = "#F6F4FF";
        ctx.strokeStyle = "#B39DDB";
        ctx.lineWidth = 1;
        ctx.setLineDash([5, 3]);
        ctx.beginPath();
        ctx.roundRect(innerLeft, y, preStateBoxWidth, preStateBoxHeight, 8);
        ctx.fill();
        ctx.stroke();
        ctx.restore();

        window.shapeGrid.drawAnalysisShape(
            ctx,
            card.preState.state,
            innerLeft + 8,
            y + 8,
            ANALYSIS_WORK_ORDER_CELL,
            ANALYSIS_WORK_ORDER_CELL);

        y += preStateBoxHeight;
    }

    if (card.steps) {
        y += 12;

        ctx.font = ANALYSIS_WORK_ORDER_LABEL_FONT;
        ctx.fillStyle = ANALYSIS_WORK_ORDER_TITLE_COLOR;
        ctx.textAlign = "left";
        ctx.textBaseline = "top";

        for (let i = 0; i < card.steps.headingLines.length; i++) {
            ctx.fillText(card.steps.headingLines[i], innerLeft, y);
            y += ANALYSIS_WORK_ORDER_LABEL_LINE_HEIGHT;
        }

        y = drawWorkOrderShapeGrid(ctx, card.steps.grid, innerLeft, y, true);
    }
    else if (card.emptyLines.length > 0) {
        y += 12;

        ctx.font = ANALYSIS_WORK_ORDER_NOTE_FONT;
        ctx.fillStyle = ANALYSIS_WORK_ORDER_NOTE_COLOR;
        ctx.textAlign = "left";
        ctx.textBaseline = "top";

        for (let i = 0; i < card.emptyLines.length; i++) {
            ctx.fillText(card.emptyLines[i], innerLeft, y);
            y += ANALYSIS_WORK_ORDER_NOTE_LINE_HEIGHT;
        }
    }

    // 输出：醒目紫色双线框 + 30px 单元格预览。
    y += 12;

    ctx.font = ANALYSIS_WORK_ORDER_LABEL_FONT;
    ctx.fillStyle = ANALYSIS_WORK_ORDER_TITLE_COLOR;
    ctx.textAlign = "left";
    ctx.textBaseline = "top";

    for (let i = 0; i < card.outputHeadingLines.length; i++) {
        ctx.fillText(card.outputHeadingLines[i], innerLeft, y);
        y += ANALYSIS_WORK_ORDER_LABEL_LINE_HEIGHT;
    }

    const outputBoxWidth = card.outputShapeWidth + 16;
    const outputBoxHeight = card.outputShapeHeight + 16;

    ctx.save();
    ctx.fillStyle = "#FAF8FF";
    ctx.strokeStyle = ANALYSIS_WORK_ORDER_ACCENT_COLOR;
    ctx.lineWidth = 2;
    ctx.beginPath();
    ctx.roundRect(innerLeft, y, outputBoxWidth, outputBoxHeight, 10);
    ctx.fill();
    ctx.stroke();
    ctx.restore();

    window.shapeGrid.drawAnalysisShape(
        ctx,
        card.output,
        innerLeft + 8,
        y + 8,
        ANALYSIS_WORK_ORDER_CELL,
        ANALYSIS_WORK_ORDER_CELL);

    y += outputBoxHeight;

    if (card.cornerLines.length > 0) {
        y += 4;

        ctx.font = ANALYSIS_WORK_ORDER_NOTE_FONT;
        ctx.fillStyle = ANALYSIS_WORK_ORDER_NOTE_COLOR;
        ctx.textAlign = "left";
        ctx.textBaseline = "top";

        for (let i = 0; i < card.cornerLines.length; i++) {
            ctx.fillText(card.cornerLines[i], innerLeft, y);
            y += ANALYSIS_WORK_ORDER_NOTE_LINE_HEIGHT;
        }
    }

    return y;
}

/*
 * 画三层卡片；层标题横跨整行，层内卡片横向成行（每行最多两张）。
 * 返回整块的下边界，供板块分隔线定位。
 */
function drawAnalysisWorkOrderLayers(ctx, layout, left, top) {
    if (!layout || !Array.isArray(layout.layers) || layout.layers.length === 0) {
        return top;
    }

    const cardWidth = layout.cardWidth;
    let layerTop = top;

    for (let i = 0; i < layout.layers.length; i++) {
        const layer = layout.layers[i];

        // 层标题左侧的主色竖条，和板块标题同一套视觉。
        ctx.fillStyle = ANALYSIS_WORK_ORDER_ACCENT_COLOR;
        ctx.fillRect(left, layerTop + 4, 4, 16);

        ctx.font = ANALYSIS_WORK_ORDER_LAYER_FONT;
        ctx.fillStyle = ANALYSIS_WORK_ORDER_TITLE_COLOR;
        ctx.textAlign = "left";
        ctx.textBaseline = "top";

        for (let j = 0; j < layer.titleLines.length; j++) {
            ctx.fillText(layer.titleLines[j], left + 12, layerTop);
            layerTop += ANALYSIS_WORK_ORDER_LAYER_LINE_HEIGHT;
        }

        layerTop += 10;

        for (let j = 0; j < layer.rows.length; j++) {
            const row = layer.rows[j];

            for (let k = 0; k < row.cards.length; k++) {
                drawAnalysisWorkOrderCard(
                    ctx,
                    row.cards[k],
                    left + k * (cardWidth + ANALYSIS_WORK_ORDER_CARD_GAP),
                    layerTop,
                    cardWidth);
            }

            layerTop += row.height;

            if (j < layer.rows.length - 1) {
                layerTop += ANALYSIS_WORK_ORDER_CARD_GAP;
            }
        }

        if (i < layout.layers.length - 1) {
            layerTop += ANALYSIS_WORK_ORDER_LAYER_GAP;
        }
    }

    return layerTop;
}

/* 供 Blazor 回读节点的真实渲染尺寸，箭头锚点据此贴合边框 */
window.shapeGridMeasureNodes = function () {    return Array.from(document.querySelectorAll(".graph-node[data-node-id]")).map(function (el) {
        const rect = el.getBoundingClientRect();

        return { id: el.getAttribute("data-node-id"), height: rect.height, width: rect.width };
    });
};
/*
 * 连线几何全部在浏览器里算：以节点真实矩形为唯一数据源，
 * 避免 C# 计算与渲染结果不一致导致的箭头偏移。
 *
 * layered = true 时用于分析页的分层制作路径图：
 * 跨层箭头走「上排底边中点 → 下排顶边中点」，同层箭头走相对侧边中点；
 * 其余页面（工作区）仍使用中心连心线与矩形边界的交点。
 */
window.shapeGridLayoutEdges = function (layered) {
    // 分析页可能同时存在交换工序与多列角工序，每个 .graph-canvas 单独校正。
    document.querySelectorAll(".graph-canvas").forEach(function (canvas) {
        layoutGraphCanvas(canvas, layered);
    });
};

function layoutGraphCanvas(canvas, layeredGraph) {
    const canvasRect = canvas.getBoundingClientRect();
    const nodes = {};

    canvas.querySelectorAll(".graph-node[data-node-id]").forEach(function (el) {
        const rect = el.getBoundingClientRect();

        nodes[el.getAttribute("data-node-id")] = {
            left: rect.left - canvasRect.left,
            top: rect.top - canvasRect.top,
            width: rect.width,
            height: rect.height
        };
    });

    function anchor(node, other) {
        const cx = node.left + node.width / 2;
        const cy = node.top + node.height / 2;
        const ox = other.left + other.width / 2;
        const oy = other.top + other.height / 2;

        let dx = ox - cx;
        let dy = oy - cy;
        const len = Math.sqrt(dx * dx + dy * dy);

        if (len < 1) { return { x: cx, y: cy }; }

        dx /= len;
        dy /= len;

        const sx = Math.abs(dx) < 1e-6 ? Number.MAX_VALUE : (node.width / 2) / Math.abs(dx);
        const sy = Math.abs(dy) < 1e-6 ? Number.MAX_VALUE : (node.height / 2) / Math.abs(dy);
        const scale = Math.min(sx, sy);

        return { x: cx + dx * scale, y: cy + dy * scale };
    }

    function layeredAnchors(from, to) {
        if (to.top >= from.top + from.height - 0.5) {
            return {
                start: { x: from.left + from.width / 2, y: from.top + from.height },
                end: { x: to.left + to.width / 2, y: to.top }
            };
        }

        if (from.top >= to.top + to.height - 0.5) {
            return {
                start: { x: from.left + from.width / 2, y: from.top },
                end: { x: to.left + to.width / 2, y: to.top + to.height }
            };
        }

        const rightward = to.left >= from.left;
        const fromY = from.top + from.height / 2;
        const toY = to.top + to.height / 2;

        return rightward
            ? {
                start: { x: from.left + from.width, y: fromY },
                end: { x: to.left, y: toY }
            }
            : {
                start: { x: from.left, y: fromY },
                end: { x: to.left + to.width, y: toY }
            };
    }

    canvas.querySelectorAll("path[data-edge-from]").forEach(function (path) {
        const from = nodes[path.getAttribute("data-edge-from")];
        const to = nodes[path.getAttribute("data-edge-to")];

        if (!from || !to) { return; }

        let a1;
        let a2;

        if (layeredGraph) {
            const anchors = layeredAnchors(from, to);
            a1 = anchors.start;
            a2 = anchors.end;
        }
        else {
            a1 = anchor(from, to);
            a2 = anchor(to, from);
        }

        let vx = a2.x - a1.x;
        let vy = a2.y - a1.y;
        const len = Math.max(1, Math.sqrt(vx * vx + vy * vy));

        vx /= len;
        vy /= len;

        // 两端各向外延伸 1px，抵消 2px 描边的一半，视觉上正好贴住边框
        const tipX = a2.x + vx * 1;
        const tipY = a2.y + vy * 1;

        const startX = a1.x - vx * 1;
        const startY = a1.y - vy * 1;

        path.setAttribute("d", "M " + startX + " " + startY + " L " + tipX + " " + tipY);

        const head = 11;
        const half = 5;
        const bx = tipX - vx * head;
        const by = tipY - vy * head;

        const polygon = canvas.querySelector(
            'polygon[data-edge-from="' + path.getAttribute("data-edge-from") +
            '"][data-edge-to="' + path.getAttribute("data-edge-to") + '"]');

        if (polygon) {
            polygon.setAttribute("points",
                tipX + "," + tipY + " " +
                (bx - vy * half) + "," + (by + vx * half) + " " +
                (bx + vy * half) + "," + (by - vx * half));
        }

        // 箭头标签（半边工序的「半破」）：跟随真实箭头中点重定位。
        const label = canvas.querySelector(
            '.angle-edge-label[data-edge-from="' + path.getAttribute("data-edge-from") +
            '"][data-edge-to="' + path.getAttribute("data-edge-to") + '"]');

        if (label) {
            label.style.left = ((startX + tipX) / 2) + "px";
            label.style.top = (((startY + tipY) / 2) - 12) + "px";
        }
    });
}
