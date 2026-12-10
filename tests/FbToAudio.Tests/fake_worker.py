"""Runs the real silero_worker.py protocol with a fake model, so tests need torch but not the Silero checkpoint."""

import os
import sys
import time

import torch

sys.path.insert(0, os.path.join(os.path.dirname(os.path.abspath(__file__)), "worker"))
import silero_worker  # noqa: E402


class FakeModel:
    speakers = ["aidar", "kseniya", "random"]

    def apply_tts(self, text=None, ssml_text=None, speaker=None, sample_rate=48000, **options):
        content = ssml_text or text
        if ssml_text and "FAILSSML" in ssml_text:
            raise ValueError("Failed to parse SSML")
        if "BROKEN" in content:
            raise RuntimeError("model failure")
        if "SLOW" in content:
            time.sleep(60)
        letters = sum(c.isalpha() for c in (text or ssml_text.split(">", 2)[2].split("<")[0]))
        return torch.full((sample_rate // 100 * letters,), 0.25)


silero_worker.load_model = lambda path, threads: FakeModel()
sys.exit(silero_worker.main())
