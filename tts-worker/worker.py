"""Tiến trình giọng đọc: nhận mỗi dòng stdin một JSON {id,text,voice,out}, trả mỗi dòng stdout một JSON."""
import json
import os
import sys

# Thư viện có thể in ra stdout; giữ riêng kênh giao thức và đẩy mọi print sang stderr.
protocol = os.fdopen(os.dup(1), "w", encoding="utf-8", newline="\n")
os.dup2(2, 1)
sys.stdin.reconfigure(encoding="utf-8")


def send(**message):
    protocol.write(json.dumps(message, ensure_ascii=False) + "\n")
    protocol.flush()


def main():
    try:
        from vieneu import Vieneu
        engine = Vieneu(backend="onnx")
        voices = [voice_id for _, voice_id in engine.list_preset_voices()]
        send(ready=True, voices=voices)
    except Exception as exc:  # báo lỗi về app thay vì chết im lặng
        send(ready=False, error=f"{type(exc).__name__}: {exc}")
        return 1

    for line in sys.stdin:
        if not line.strip():
            continue
        request = json.loads(line)
        try:
            audio = engine.infer(request["text"], voice=request["voice"])
            engine.save(audio, request["out"])
            send(id=request["id"], ok=True)
        except Exception as exc:
            send(id=request["id"], ok=False, error=f"{type(exc).__name__}: {exc}")
    return 0


if __name__ == "__main__":
    sys.exit(main())
