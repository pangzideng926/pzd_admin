import { Camera, Flashlight, X } from 'lucide-react';
import { useCallback, useEffect, useRef, useState } from 'react';

interface BarcodeDetectorResultItem {
  rawValue?: string;
}

interface NativeBarcodeDetector {
  detect(source: ImageBitmapSource): Promise<BarcodeDetectorResultItem[]>;
}

type BarcodeDetectorConstructor = new (options?: {
  formats?: string[];
}) => NativeBarcodeDetector;

interface PdaCameraScannerModalProps {
  open: boolean;
  onClose: () => void;
  onDetected: (value: string) => void;
}

const SUPPORTED_FORMATS = [
  'code_128',
  'code_39',
  'ean_13',
  'ean_8',
  'qr_code',
  'data_matrix',
  'itf',
];

function PdaCameraScannerBody({
  onClose,
  onDetected,
}: Omit<PdaCameraScannerModalProps, 'open'>) {
  const videoRef = useRef<HTMLVideoElement | null>(null);
  const streamRef = useRef<MediaStream | null>(null);
  const detectedOnceRef = useRef(false);

  const [statusError, setStatusError] = useState<string | null>(null);
  const [torchSupported, setTorchSupported] = useState(false);
  const [torchOn, setTorchOn] = useState(false);
  const [manualFallback, setManualFallback] = useState('');

  const stopTracks = useCallback(() => {
    const stream = streamRef.current;
    if (stream) {
      for (const track of stream.getTracks()) {
        track.stop();
      }
      streamRef.current = null;
    }
    if (videoRef.current) {
      videoRef.current.srcObject = null;
    }
  }, []);

  useEffect(() => {
    let cancelled = false;
    let pollTimer: number | null = null;

    const startCamera = async () => {
      await Promise.resolve();
      if (cancelled) return;

      const DetectorCtor = (
        window as unknown as { BarcodeDetector?: BarcodeDetectorConstructor }
      ).BarcodeDetector;

      if (!navigator.mediaDevices?.getUserMedia) {
        setStatusError(
          '当前浏览器不支持摄像头访问（需使用 HTTPS 或本机环境），请使用扫码枪或手动录入。',
        );
        return;
      }

      if (!DetectorCtor) {
        setStatusError(
          '当前 WebView 内核未提供原生 BarcodeDetector 解码能力，建议使用硬件扫码枪或手动输入条码。',
        );
        return;
      }

      let detector: NativeBarcodeDetector;
      try {
        detector = new DetectorCtor({ formats: SUPPORTED_FORMATS });
      } catch {
        detector = new DetectorCtor();
      }

      try {
        const stream = await navigator.mediaDevices.getUserMedia({
          video: {
            facingMode: { ideal: 'environment' },
            width: { ideal: 1280 },
            height: { ideal: 720 },
          },
          audio: false,
        });
        if (cancelled) {
          for (const t of stream.getTracks()) t.stop();
          return;
        }
        streamRef.current = stream;

        const videoEl = videoRef.current;
        if (videoEl) {
          videoEl.srcObject = stream;
          await videoEl.play().catch(() => {});
        }

        const track = stream.getVideoTracks()[0];
        if (track && typeof track.getCapabilities === 'function') {
          const caps = track.getCapabilities() as { torch?: boolean };
          setTorchSupported(Boolean(caps?.torch));
        }

        const scanFrame = async () => {
          if (cancelled || detectedOnceRef.current) {
            return;
          }
          const el = videoRef.current;
          if (el && el.readyState >= 2) {
            try {
              const codes = await detector.detect(el);
              const first = codes.find((c) => c.rawValue && c.rawValue.trim().length > 0);
              if (first?.rawValue && !detectedOnceRef.current) {
                detectedOnceRef.current = true;
                stopTracks();
                onDetected(first.rawValue.trim());
                onClose();
                return;
              }
            } catch {
              // 单帧解码失败忽略，继续下一帧
            }
          }
          if (!cancelled) {
            pollTimer = window.setTimeout(() => void scanFrame(), 220);
          }
        };

        pollTimer = window.setTimeout(() => void scanFrame(), 250);
      } catch (err) {
        if (cancelled) return;
        const msg =
          err instanceof Error && err.name === 'NotAllowedError'
            ? '摄像头权限被拒绝，请在系统/浏览器设置中允许相机权限后重试。'
            : '无法打开后置摄像头，请检查相机是否被占用或改用硬件扫码枪。';
        setStatusError(msg);
      }
    };

    void startCamera();

    return () => {
      cancelled = true;
      if (pollTimer !== null) {
        window.clearTimeout(pollTimer);
      }
      stopTracks();
    };
  }, [onClose, onDetected, stopTracks]);

  const toggleTorch = async () => {
    const track = streamRef.current?.getVideoTracks()[0];
    if (!track || typeof track.applyConstraints !== 'function') {
      return;
    }
    try {
      const next = !torchOn;
      await track.applyConstraints({
        advanced: [{ torch: next } as MediaTrackConstraintSet],
      });
      setTorchOn(next);
    } catch {
      // 忽略补光灯切换失败
    }
  };

  return (
    <div
      role="dialog"
      aria-modal="true"
      aria-label="摄像头备用扫码"
      data-testid="pda-camera-modal"
      className="fixed inset-0 z-50 flex flex-col bg-slate-950/95 p-4 text-white"
    >
      <div className="flex items-center justify-between border-b border-slate-800 pb-3">
        <div className="flex items-center gap-2 text-sm font-bold">
          <Camera className="h-5 w-5 text-blue-400" />
          <span>摄像头备用扫码（对准一维码 / 二维码）</span>
        </div>
        <div className="flex items-center gap-2">
          {torchSupported ? (
            <button
              type="button"
              onClick={() => void toggleTorch()}
              className={`inline-flex h-9 items-center gap-1 rounded-lg px-3 text-xs font-bold ${
                torchOn ? 'bg-amber-500 text-slate-950' : 'bg-slate-800 text-slate-200'
              }`}
            >
              <Flashlight className="h-4 w-4" />
              {torchOn ? '关灯' : '补光灯'}
            </button>
          ) : null}
          <button
            type="button"
            aria-label="关闭摄像头扫码"
            onClick={() => {
              stopTracks();
              onClose();
            }}
            className="flex h-9 w-9 items-center justify-center rounded-lg bg-slate-800 text-slate-200 hover:bg-slate-700"
          >
            <X className="h-5 w-5" />
          </button>
        </div>
      </div>

      <div className="relative my-4 flex flex-1 items-center justify-center overflow-hidden rounded-2xl border border-slate-700 bg-black">
        <video
          ref={videoRef}
          playsInline
          muted
          className="h-full w-full object-cover"
        />
        <div className="pointer-events-none absolute inset-0 flex items-center justify-center">
          <div className="h-44 w-64 rounded-xl border-2 border-blue-400/90 shadow-[0_0_0_9999px_rgba(2,6,23,0.45)]" />
        </div>
        {statusError ? (
          <div className="absolute inset-x-4 bottom-4 rounded-xl border border-amber-400/60 bg-slate-900/95 p-3 text-xs text-amber-200">
            <div className="font-bold text-amber-300">摄像头不可用或内核受限</div>
            <div className="mt-1 leading-relaxed">{statusError}</div>
          </div>
        ) : null}
      </div>

      <div className="flex gap-2 rounded-xl bg-slate-900 p-2.5">
        <input
          type="text"
          value={manualFallback}
          onChange={(e) => setManualFallback(e.target.value)}
          placeholder="识别不到时可在此输入条码提交"
          className="h-10 flex-1 rounded-lg border border-slate-700 bg-slate-800 px-3 text-sm text-white placeholder:text-slate-400"
        />
        <button
          type="button"
          disabled={!manualFallback.trim()}
          onClick={() => {
            const val = manualFallback.trim();
            if (!val) return;
            stopTracks();
            onDetected(val);
            onClose();
          }}
          className="h-10 rounded-lg bg-blue-600 px-4 text-xs font-bold text-white disabled:bg-slate-700 disabled:text-slate-400"
        >
          确认条码
        </button>
      </div>
    </div>
  );
}

export function PdaCameraScannerModal({
  open,
  onClose,
  onDetected,
}: PdaCameraScannerModalProps) {
  if (!open) {
    return null;
  }
  return <PdaCameraScannerBody onClose={onClose} onDetected={onDetected} />;
}
