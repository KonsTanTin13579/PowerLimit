FROM eclipse-mosquitto:2
RUN apk add --no-cache openssl
COPY provision.sh /provision.sh
RUN sed -i 's/\r$//' /provision.sh
ENTRYPOINT ["/bin/sh", "/provision.sh"]
