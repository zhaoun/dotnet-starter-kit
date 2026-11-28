FROM ccr.ccs.tencentyun.com/ags-image/sandbox-code:latest

LABEL org.opencontainers.image.title="FullStackHero Office Sandbox" \
      org.opencontainers.image.description="Tencent AGSX sandbox with Word, Excel and PowerPoint Python libraries."

COPY requirements.txt /tmp/office-sandbox-requirements.txt

RUN python3 -m pip install --no-cache-dir --upgrade pip \
    && python3 -m pip install --no-cache-dir -r /tmp/office-sandbox-requirements.txt \
    && rm -f /tmp/office-sandbox-requirements.txt

ENV PYTHONDONTWRITEBYTECODE=1 \
    PYTHONUNBUFFERED=1 \
    PIP_DISABLE_PIP_VERSION_CHECK=1

ENTRYPOINT ["/init"]
CMD ["sleep", "infinity"]
