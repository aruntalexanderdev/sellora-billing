import { create } from 'qrcode';

export interface QrDrawing {
  /** Modules per side (the quiet zone is included). */
  size: number;
  /** One SVG path covering every dark module, in module units. */
  path: string;
}

const QUIET_ZONE = 2;

/**
 * Encodes `text` as a QR code and returns it as a single SVG path, so it is drawn without a canvas or innerHTML
 * (works offline and in tests). The text is the server's `intentUri`, never rebuilt here.
 */
export function qrDrawing(text: string): QrDrawing {
  const qr = create(text, { errorCorrectionLevel: 'M' });
  const n = qr.modules.size;
  const data = qr.modules.data as ArrayLike<number>;
  let path = '';
  for (let row = 0; row < n; row++) {
    for (let col = 0; col < n; col++) {
      if (data[row * n + col]) path += `M${col + QUIET_ZONE} ${row + QUIET_ZONE}h1v1h-1z`;
    }
  }
  return { size: n + QUIET_ZONE * 2, path };
}
