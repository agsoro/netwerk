FROM python:3.12-slim
WORKDIR /sim
RUN pip install --no-cache-dir pysnmp==7.1.16
COPY snmp_sim.py .
EXPOSE 1161/udp
CMD ["python", "snmp_sim.py"]
