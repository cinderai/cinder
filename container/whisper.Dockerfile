FROM python:3.12-slim
ARG GPU=
RUN pip install --no-cache-dir "fastapi>=0.110" "uvicorn>=0.29" "faster-whisper>=1.0" "av<17" numpy ${GPU:+nvidia-cublas-cu12 "nvidia-cudnn-cu12>=9,<10"} \
 && useradd --uid 1654 --create-home whisper \
 && mkdir /models \
 && chown whisper:whisper /models
WORKDIR /whisper
COPY container/assets/services/ ./
ENV HF_HOME=/models LD_LIBRARY_PATH=/usr/local/lib/python3.12/site-packages/nvidia/cublas/lib:/usr/local/lib/python3.12/site-packages/nvidia/cudnn/lib
USER whisper
EXPOSE 7871
CMD ["uvicorn", "whisper_server:app", "--host", "0.0.0.0", "--port", "7871"]
