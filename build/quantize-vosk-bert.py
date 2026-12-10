"""Dynamic int8 quantization of the Vosk ruBERT (MatMul and Gather weights).

Usage: python build/quantize-vosk-bert.py <bert/model.onnx> <bert.int8.onnx>
"""
import sys

from onnxruntime.quantization import QuantType, quantize_dynamic

source, destination = sys.argv[1], sys.argv[2]
quantize_dynamic(
    model_input=source,
    model_output=destination,
    weight_type=QuantType.QInt8,
    extra_options={"MatMulConstBOnly": True},
)
