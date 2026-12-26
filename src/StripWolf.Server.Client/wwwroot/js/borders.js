// Finds the empty light border around a page, to show the page without it while reading (reader.js). The StripWolf app uses the same
// rules (WhiteBorders.cs). Careful on purpose: a side without a plain light border stays as it is, a page number or a balloon that
// sticks out stops the crop, and no side loses more than a fifth of the page.

// the width a page is looked at: enough to find the border to about half a percent
const SAMPLE_WIDTH = 400;
const MAX_SAMPLE_HEIGHT = 1600;
// the darkest paper (0-255): old paper is yellow, but a grey or coloured background belongs to the page
const MIN_PAPER_LUMINANCE = 180;
// how much darker than the paper a pixel can be: paper texture and JPEG noise
const TOLERANCE = 28;
// the part of a line that can be darker: dust and specks
const MAX_SPECKS = 0.005;
// the most a side can lose, so that a page with one small drawing in the middle is not blown up
const MAX_CROP = 0.2;
// the part of the page kept around the content
const MARGIN = 0.005;
// less than this is not worth it
const MIN_CROP = 0.01;

/** The part of a page to show, as fractions of it */
export const WHOLE_PAGE = Object.freeze({ x: 0, y: 0, w: 1, h: 1 });

const median = (luminance, start, step, count) => {
    const histogram = new Uint32Array(256);
    for (let i = 0; i < count; i++) histogram[luminance[start + i * step]]++;
    let value = 0, seen = histogram[0];
    while (seen <= count / 2) seen += histogram[++value];
    return value;
};

/** The number of lines from one side on that are only paper */
const borderLines = (luminance, start, lineStep, lineCount, pixelStep, pixelCount) => {
    const paper = median(luminance, start, pixelStep, pixelCount);
    if (paper < MIN_PAPER_LUMINANCE) return 0;
    const maxSpecks = Math.floor(pixelCount * MAX_SPECKS);
    for (let line = 0; line < lineCount; line++) {
        let specks = 0;
        for (let i = 0; i < pixelCount; i++) {
            if (luminance[start + line * lineStep + i * pixelStep] < paper - TOLERANCE && ++specks > maxSpecks) return line;
        }
    }
    return lineCount;
};

const crop = (lines, size) => {
    const part = Math.min(MAX_CROP, lines / size - MARGIN);
    return part < MIN_CROP ? 0 : part;
};

/** The part of the page inside its light border: luminance is one byte (0-255) per pixel, row after row */
export function findBorders(luminance, width, height) {
    if (width < 20 || height < 20 || luminance.length < width * height) return WHOLE_PAGE;
    const top = borderLines(luminance, 0, width, height, 1, width);
    if (top === height) return WHOLE_PAGE; // an empty page
    const bottom = borderLines(luminance, (height - 1) * width, -width, height, 1, width);
    const left = borderLines(luminance, 0, 1, width, width, height);
    const right = borderLines(luminance, width - 1, -1, width, width, height);
    const x = crop(left, width), y = crop(top, height);
    const w = 1 - x - crop(right, width), h = 1 - y - crop(bottom, height);
    return w === 1 && h === 1 ? WHOLE_PAGE : { x, y, w, h };
}

/** The part of a loaded image (of this server) inside its light border */
export function bordersOf(img) {
    const width = Math.min(SAMPLE_WIDTH, img.naturalWidth);
    const height = Math.min(MAX_SAMPLE_HEIGHT, Math.round(img.naturalHeight * width / img.naturalWidth));
    if (!(width >= 20 && height >= 20)) return WHOLE_PAGE;
    const canvas = document.createElement('canvas');
    canvas.width = width;
    canvas.height = height;
    const context = canvas.getContext('2d', { willReadFrequently: true });
    if (!context) return WHOLE_PAGE;
    // a transparent page lies on white
    context.fillStyle = '#fff';
    context.fillRect(0, 0, width, height);
    context.drawImage(img, 0, 0, width, height);
    const pixels = context.getImageData(0, 0, width, height).data;
    const luminance = new Uint8Array(width * height);
    for (let i = 0, p = 0; i < luminance.length; i++, p += 4) {
        luminance[i] = (pixels[p] * 299 + pixels[p + 1] * 587 + pixels[p + 2] * 114) / 1000;
    }
    return findBorders(luminance, width, height);
}
