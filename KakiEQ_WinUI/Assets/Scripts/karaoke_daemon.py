import sys
import os
import wave
import shutil
import subprocess
import urllib.request
import numpy as np
import torch
import sphn
import julius

for _stream in (sys.stdin, sys.stdout, sys.stderr):
    try:
        if hasattr(_stream, "reconfigure"):
            _stream.reconfigure(encoding="utf-8", errors="replace")
    except Exception:
        pass

try:
    import onnxruntime as ort
    HAS_ORT = True
except ImportError:
    HAS_ORT = False


def report_progress(pct, job_id=None):
    if job_id:
        sys.stdout.write(f"PROGRESS:{job_id}:{pct}\n")
    else:
        sys.stdout.write(f"PROGRESS:{pct}\n")
    sys.stdout.flush()


def ensure_model_path(job_id=None):
    app_models = os.path.expandvars("%LOCALAPPDATA%/KakiEQ/Models")
    os.makedirs(app_models, exist_ok=True)
    model_path = os.path.join(app_models, "UVR_MDXNET_1_9703.onnx")

    if not os.path.exists(model_path):
        report_progress(2, job_id)
        url = "https://github.com/TRvlvr/model_repo/releases/download/all_public_uvr_models/UVR_MDXNET_1_9703.onnx"
        sys.stderr.write("Descargando modelo ultrarrapido UVR_MDXNET_1_9703 (28 MB)...\n")
        sys.stderr.flush()
        tmp_model = model_path + ".downloading"
        urllib.request.urlretrieve(url, tmp_model)
        os.replace(tmp_model, model_path)

    return model_path


def _read_pcm_wave_builtin(input_path):
    """Fast built-in reader for uncompressed PCM WAV files (8/16/24/32-bit)."""
    with wave.open(input_path, "rb") as wf:
        ch = wf.getnchannels()
        sw = wf.getsampwidth()
        sr = wf.getframerate()
        nframes = wf.getnframes()
        raw = wf.readframes(nframes)

    if sw == 1:
        arr = (np.frombuffer(raw, dtype=np.uint8).astype(np.float32) - 128.0) / 128.0
    elif sw == 2:
        arr = np.frombuffer(raw, dtype="<i2").astype(np.float32) / 32768.0
    elif sw == 3:
        b = np.frombuffer(raw, dtype=np.uint8).reshape(-1, 3)
        signed = (b[:, 0].astype(np.int32) | (b[:, 1].astype(np.int32) << 8) | (b[:, 2].astype(np.int8).astype(np.int32) << 16))
        arr = signed.astype(np.float32) / 8388608.0
    elif sw == 4:
        arr = np.frombuffer(raw, dtype="<i4").astype(np.float32) / 2147483648.0
    else:
        raise ValueError(f"Unsupported WAV sample width: {sw}")

    if ch > 1:
        arr = arr.reshape(-1, ch).T
    else:
        arr = arr.reshape(1, -1)
    return np.ascontiguousarray(arr, dtype=np.float32), sr


def _find_ffmpeg():
    exe = shutil.which("ffmpeg")
    if exe:
        return exe
    for candidate in (
        r"C:\ffmpeg\bin\ffmpeg.exe",
        os.path.expandvars(r"%LOCALAPPDATA%\Microsoft\WinGet\Links\ffmpeg.exe"),
        os.path.expandvars(r"%ProgramFiles%\ffmpeg\bin\ffmpeg.exe"),
    ):
        if os.path.exists(candidate):
            return candidate
    return None


def _read_via_ffmpeg(input_path):
    ffmpeg = _find_ffmpeg()
    if not ffmpeg:
        raise RuntimeError("ffmpeg executable not found")
    cmd = [
        ffmpeg, "-v", "error", "-i", input_path,
        "-vn", "-f", "f32le", "-acodec", "pcm_f32le", "-ac", "2", "-ar", "44100", "pipe:1"
    ]
    creationflags = getattr(subprocess, "CREATE_NO_WINDOW", 0)
    res = subprocess.run(cmd, stdout=subprocess.PIPE, stderr=subprocess.PIPE, creationflags=creationflags)
    if res.returncode != 0 or len(res.stdout) < 8:
        err = res.stderr.decode("utf-8", errors="replace").strip()
        raise RuntimeError(f"ffmpeg decode failed: {err}")
    arr = np.frombuffer(res.stdout, dtype="<f4").reshape(-1, 2).T
    return np.ascontiguousarray(arr, dtype=np.float32), 44100


def load_audio_universal(input_path):
    errors = []

    # 1. Native PCM WAV fast-path (used whenever C# pre-decodes via BASS/MediaFoundation)
    if input_path.lower().endswith(".wav"):
        try:
            return _read_pcm_wave_builtin(input_path)
        except Exception as e:
            errors.append(f"wave:{e}")

    # 2. sphn (FLAC, MP3, OGG Vorbis, standard WAV)
    try:
        wav, sr = sphn.read(input_path)
        return np.asarray(wav, dtype=np.float32), int(sr)
    except Exception as e:
        errors.append(f"sphn:{e}")

    # 3. Optional Python audio libraries (PyAV / soundfile / torchaudio) if present
    try:
        import soundfile as sf
        data, sr = sf.read(input_path, dtype="float32", always_2d=True)
        return np.ascontiguousarray(data.T, dtype=np.float32), int(sr)
    except Exception as e:
        errors.append(f"soundfile:{e}")

    try:
        import av
        with av.open(input_path) as container:
            stream = next((s for s in container.streams if s.type == "audio"), None)
            if stream is None:
                raise RuntimeError("No audio stream")
            resampler = av.AudioResampler(format="fltp", layout="stereo", rate=44100)
            chunks = []
            for frame in container.decode(stream):
                for rf in resampler.resample(frame):
                    chunks.append(rf.to_ndarray())
            for rf in resampler.resample(None):
                chunks.append(rf.to_ndarray())
            if not chunks:
                raise RuntimeError("Empty decoded audio")
            return np.ascontiguousarray(np.concatenate(chunks, axis=1), dtype=np.float32), 44100
    except Exception as e:
        errors.append(f"av:{e}")

    # 4. FFmpeg CLI fallback
    try:
        return _read_via_ffmpeg(input_path)
    except Exception as e:
        errors.append(f"ffmpeg:{e}")

    raise RuntimeError("No se pudo decodificar el archivo de audio (" + " | ".join(errors) + ")")


def normalize_stereo(wav):
    if wav.ndim == 1:
        return np.stack([wav, wav], axis=0)
    if wav.shape[0] == 1:
        return np.concatenate([wav, wav], axis=0)
    if wav.shape[0] == 2:
        return wav
    if wav.shape[0] >= 5:
        # Surround fold-down preserving center vocal channel (index 2)
        fl = wav[0]
        fr = wav[1]
        c = wav[2] * 0.7071
        sl = wav[4] * 0.5
        sr = wav[5] * 0.5 if wav.shape[0] >= 6 else sl
        return np.clip(np.stack([fl + c + sl, fr + c + sr], axis=0) * 0.72, -1.0, 1.0)
    return wav[:2]


class MdxKaraokeEngine:
    def __init__(self):
        self.sess = None
        self.n_fft = 6144
        self.hop_length = 1024
        self.dim_f = 2048
        self.dim_t = 256
        self.trim = self.n_fft // 2
        self.chunk_size = self.hop_length * (self.dim_t - 1)
        self.gen_size = self.chunk_size - 2 * self.trim
        self.hann_window = torch.hann_window(self.n_fft, periodic=True)

    def initialize(self):
        if not HAS_ORT:
            raise RuntimeError("onnxruntime no esta instalado en el entorno Python")

        model_path = ensure_model_path()
        opts = ort.SessionOptions()
        opts.graph_optimization_level = ort.GraphOptimizationLevel.ORT_ENABLE_ALL

        dummy = np.random.randn(1, 4, self.dim_f, self.dim_t).astype(np.float32)

        # Try DirectML GPU acceleration first, fallback cleanly to CPU if session creation or shader warmup fails
        try:
            self.sess = ort.InferenceSession(model_path, sess_options=opts, providers=["DmlExecutionProvider", "CPUExecutionProvider"])
            self.sess.run(["output"], {"input": dummy})
        except Exception:
            self.sess = ort.InferenceSession(model_path, sess_options=opts, providers=["CPUExecutionProvider"])
            self.sess.run(["output"], {"input": dummy})

    def separate(self, input_path, output_path, job_id=None):
        report_progress(5, job_id)

        wav, sr = load_audio_universal(input_path)
        wav = normalize_stereo(wav)

        if sr != 44100:
            wav_tensor = torch.from_numpy(np.ascontiguousarray(wav)).float()
            wav_tensor = julius.resample_frac(wav_tensor, sr, 44100)
            wav = wav_tensor.numpy()
            sr = 44100

        if wav.shape[-1] == 0:
            raise ValueError("El archivo de audio no contiene muestras reproducibles")

        peak = float(np.abs(wav).max())
        if peak > 0.0:
            wav = wav / peak

        report_progress(10, job_id)

        pad = self.gen_size + self.trim - (wav.shape[-1] % self.gen_size)
        mixture = np.concatenate(
            [np.zeros((2, self.trim), dtype=np.float32), wav, np.zeros((2, pad), dtype=np.float32)],
            axis=1,
        )
        n_chunks = max(1, (mixture.shape[-1] - self.trim) // self.gen_size)

        report_progress(15, job_id)

        out_chunks = []
        for i in range(n_chunks):
            start = i * self.gen_size
            chunk = mixture[:, start : start + self.chunk_size]
            if chunk.shape[1] < self.chunk_size:
                chunk = np.pad(chunk, ((0, 0), (0, self.chunk_size - chunk.shape[1])))

            w = torch.from_numpy(chunk)
            s = torch.stft(w, n_fft=self.n_fft, hop_length=self.hop_length, window=self.hann_window, center=True, return_complex=True)
            s = torch.view_as_real(s)
            s = s.permute([0, 3, 1, 2]).reshape([1, 4, s.shape[1], s.shape[2]])
            spek = s[:, :, :self.dim_f, :self.dim_t].numpy()
            spek[:, :, :3, :] = 0

            pred = self.sess.run(["output"], {"input": spek})[0]

            pred_t = torch.from_numpy(pred)
            num_bins = self.n_fft // 2 + 1
            if self.dim_f < num_bins:
                pad_t = torch.zeros(1, 4, num_bins - self.dim_f, self.dim_t)
                pred_t = torch.cat([pred_t, pad_t], dim=2)

            left_c = torch.complex(pred_t[0, 0], pred_t[0, 1])
            right_c = torch.complex(pred_t[0, 2], pred_t[0, 3])
            c = torch.stack([left_c, right_c])
            inv = torch.istft(c, n_fft=self.n_fft, hop_length=self.hop_length, window=self.hann_window, center=True, length=self.chunk_size)
            out_chunks.append(inv[:, self.trim : self.trim + self.gen_size].numpy())

            pct = min(95, int(15 + 80 * ((i + 1) / n_chunks)))
            report_progress(pct, job_id)

        vocals = np.concatenate(out_chunks, axis=1)[:, :wav.shape[-1]]

        # Invert: Instrumental = mix - (vocals * compensation)
        instrumental = wav - (vocals * 1.035)
        if peak > 0.0:
            instrumental = instrumental * peak

        instrumental = np.clip(instrumental, -1.0, 1.0)
        report_progress(97, job_id)

        # Write clean WAV container to output_path
        int_audio = (instrumental * 32767.0).astype(np.int16)
        interleaved = np.ascontiguousarray(int_audio.T)

        out_dir = os.path.dirname(output_path)
        if out_dir and not os.path.exists(out_dir):
            os.makedirs(out_dir, exist_ok=True)

        temp_out = output_path + ".tmp"
        with wave.open(temp_out, "wb") as wf:
            wf.setnchannels(2)
            wf.setsampwidth(2)
            wf.setframerate(sr)
            wf.writeframes(interleaved.tobytes())

        if os.path.exists(output_path):
            try:
                os.remove(output_path)
            except Exception:
                pass
        os.rename(temp_out, output_path)

        report_progress(100, job_id)
        if job_id:
            sys.stdout.write(f"SUCCESS\t{job_id}\t{output_path}\n")
        else:
            sys.stdout.write(f"SUCCESS\t{output_path}\n")
        sys.stdout.flush()


def _emit_error(err, job_id=None):
    clean = str(err).replace("\r", " ").replace("\n", " ").strip()
    if job_id:
        sys.stdout.write(f"ERROR\t{job_id}\t{clean}\n")
    else:
        sys.stdout.write(f"ERROR\t{clean}\n")
    sys.stdout.flush()


def run_daemon():
    try:
        engine = MdxKaraokeEngine()
        engine.initialize()
        sys.stdout.write("DAEMON_READY\n")
        sys.stdout.flush()
    except Exception as e:
        _emit_error(f"Daemon init failed: {e}")
        return

    while True:
        line = sys.stdin.readline()
        if not line:
            break
        line = line.strip()
        if not line:
            continue
        if line == "EXIT":
            break

        if line.startswith("PROCESS\t"):
            parts = line[8:].split("\t")
            if len(parts) >= 3:
                job_id, in_path, out_path = parts[0], parts[1], parts[2]
            elif len(parts) == 2:
                job_id = None
                in_path, out_path = parts[0], parts[1]
            else:
                continue

            try:
                engine.separate(in_path, out_path, job_id=job_id)
            except Exception as e:
                _emit_error(e, job_id=job_id)


def main():
    if len(sys.argv) >= 3:
        in_path, out_path = sys.argv[1], sys.argv[2]
        try:
            engine = MdxKaraokeEngine()
            engine.initialize()
            engine.separate(in_path, out_path)
        except Exception as e:
            _emit_error(e)
            sys.exit(1)
    else:
        run_daemon()


if __name__ == "__main__":
    main()
