"""Silero TTS worker for FbToAudio.

Loads the model once, then reads one JSON request per line from stdin and answers with
JSON events on stdout:

    -> {"cmd": "synth", "speaker": "kseniya", "rate": "medium", "out": "C:/x.wav",
        "segments": [{"text": "Глава первая."}, {"pause": 900}]}
    <- {"event": "progress", "done": 1, "total": 2}
    <- {"event": "done", "seconds": 1.7}
    -> {"cmd": "exit"}
"""

import argparse
import json
import sys
import wave
from array import array
from xml.sax.saxutils import escape

PROTOCOL = sys.stdout
# The model package prints warnings; keep stdout clean for the protocol.
sys.stdout = sys.stderr

SAMPLE_RATE = 48000
RATES = {"x-slow", "slow", "medium", "fast", "x-fast"}
DEFAULT_SPEAKERS = ["aidar", "baya", "kseniya", "xenia", "eugene"]
TTS_OPTIONS = dict(put_accent=True, put_yo=True, put_stress_homo=True, put_yo_homo=True)


def send(event, **data):
    PROTOCOL.write(json.dumps({"event": event, **data}, ensure_ascii=False) + "\n")
    PROTOCOL.flush()


def load_model(path, threads):
    import torch

    torch.set_num_threads(threads)
    model = torch.package.PackageImporter(path).load_pickle("tts_models", "model")
    model.to(torch.device("cpu"))
    return model


def to_pcm16(audio):
    import torch

    pcm = (audio.clamp(-1, 1) * 32767).to(torch.int16)
    try:
        return pcm.numpy().tobytes()
    except Exception:
        return array("h", pcm.tolist()).tobytes()


def synthesize(model, text, speaker, rate):
    options = dict(speaker=speaker, sample_rate=SAMPLE_RATE, **TTS_OPTIONS)
    ssml = f'<speak><prosody rate="{rate}">{escape(text)}</prosody></speak>'
    try:
        return model.apply_tts(ssml_text=ssml, **options)
    except ValueError as error:
        print(f"SSML failed, plain text fallback: {error}", file=sys.stderr)
        return model.apply_tts(text=text, **options)


def handle_synth(model, request):
    speaker = request["speaker"]
    rate = request.get("rate", "medium")
    if rate not in RATES:
        raise ValueError(f"Unknown rate: {rate}")
    segments = request["segments"]

    frames = 0
    with wave.open(request["out"], "wb") as output:
        output.setnchannels(1)
        output.setsampwidth(2)
        output.setframerate(SAMPLE_RATE)
        for index, segment in enumerate(segments):
            if segment.get("pause"):
                silence = int(SAMPLE_RATE * segment["pause"] / 1000)
                output.writeframes(b"\x00\x00" * silence)
                frames += silence
            elif segment.get("text"):
                try:
                    pcm = to_pcm16(synthesize(model, segment["text"], speaker, rate))
                    output.writeframes(pcm)
                    frames += len(pcm) // 2
                except Exception as error:
                    send("warning", message=str(error), text=segment["text"])
            send("progress", done=index + 1, total=len(segments))

    send("done", seconds=frames / SAMPLE_RATE)


def main(argv=None):
    parser = argparse.ArgumentParser()
    parser.add_argument("--model", required=True)
    parser.add_argument("--threads", type=int, default=4)
    args = parser.parse_args(argv)

    sys.stdin.reconfigure(encoding="utf-8")
    try:
        model = load_model(args.model, args.threads)
    except Exception as error:
        send("error", message=f"Failed to load model {args.model}: {error}")
        return 1

    speakers = [s for s in getattr(model, "speakers", []) if s != "random"] or DEFAULT_SPEAKERS
    send("ready", speakers=speakers, sample_rate=SAMPLE_RATE)

    for line in sys.stdin:
        if not line.strip():
            continue
        try:
            request = json.loads(line)
            command = request.get("cmd")
            if command == "exit":
                break
            if command == "synth":
                handle_synth(model, request)
            else:
                send("error", message=f"Unknown command: {command}")
        except Exception as error:
            send("error", message=f"{type(error).__name__}: {error}")
    return 0


if __name__ == "__main__":
    sys.exit(main())
