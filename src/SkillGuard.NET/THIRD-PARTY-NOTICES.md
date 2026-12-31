# Third-party notices

The preprocessing and inference code adapts [SkillGuard by 416rehman](https://github.com/416rehman/SkillGuard/tree/b1fc65723c18e7b2b9ef56d4b7feb29a28559cd8)
from [features.py](https://github.com/416rehman/SkillGuard/blob/b1fc65723c18e7b2b9ef56d4b7feb29a28559cd8/src/skillguard/features.py)
and [scanner.py](https://github.com/416rehman/SkillGuard/blob/b1fc65723c18e7b2b9ef56d4b7feb29a28559cd8/src/skillguard/scanner.py).
The [upstream license](https://github.com/416rehman/SkillGuard/blob/b1fc65723c18e7b2b9ef56d4b7feb29a28559cd8/LICENSE) is
Apache License 2.0. The license text is included in [LICENSE.txt](LICENSE.txt).

The modified implementation runs in C# with ONNX Runtime. It uses a byte-level tokenizer for the pinned
Fast model, reads resources in memory, limits input and decoding work, and approximates Python syntax
features with lexical analysis. It returns the calibrated verdict and omits category scores and evidence excerpts.

The [SkillGuard Fast model files](https://huggingface.co/watchdogsrox/SkillGuard/tree/f9c4c629c0c89ad0f381a23d979db15055709355/fast)
by watchdogsrox are included unmodified under the [Apache License 2.0](https://huggingface.co/watchdogsrox/SkillGuard/blob/f9c4c629c0c89ad0f381a23d979db15055709355/LICENSE).
The fast bundle consists of `manifest.json`, `skillguard_bpe_12k_v3.json` and `skillguard_int8.onnx`.
No evaluation datasets are included.

The server also includes Microsoft ONNX Runtime. Its MIT license and third-party notices accompany
the deployed model as `ONNX-Runtime-LICENSE.txt` and `ONNX-Runtime-ThirdPartyNotices.txt`.
