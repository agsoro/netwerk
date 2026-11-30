FROM python:3.12-slim
WORKDIR /sim
RUN pip install --no-cache-dir asyncssh==2.20.0
COPY ssh_sim.py .
EXPOSE 2222
CMD ["python", "ssh_sim.py"]
