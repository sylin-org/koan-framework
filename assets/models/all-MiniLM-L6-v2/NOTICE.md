# all-MiniLM-L6-v2 (third-party model)

The files in this directory are not Koan source. They are a redistributed sentence-embedding model that the
ONNX connector's samples and tests load in-process.

| | |
|---|---|
| Model | `sentence-transformers/all-MiniLM-L6-v2` |
| Upstream | https://huggingface.co/sentence-transformers/all-MiniLM-L6-v2 |
| Licence | Apache License 2.0, as stated on the upstream model card |
| Base model | `nreimers/MiniLM-L6-H384-uncased` (fine-tuned by the sentence-transformers project) |
| Files | `model_quantized.onnx` (quantized ONNX export of the model), `vocab.txt` (its WordPiece vocabulary) |
| Changes | None made by Koan. The files are redistributed as obtained. |

`model_quantized.onnx` SHA-256: `afdb6f1a0e45b715d0bb9b11772f032c399babd23bfc31fed1c170afc848bdb1`

The Apache License 2.0 text is the [LICENSE](../../../LICENSE) file at the root of this repository; it is the
same licence Koan itself is under. Copyright in the model remains with its authors.

## Provenance gap

The files were added on 2026-06-21 (commit `0760bc864`) without a record of which ONNX export they were
downloaded from. A quantized ONNX export of this model is published under Apache-2.0 at
https://huggingface.co/Xenova/all-MiniLM-L6-v2, but that origin is not confirmed for these exact bytes. Anyone who
can confirm the source should record it here and compare the checksum above.
