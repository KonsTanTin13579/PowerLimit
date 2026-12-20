idf_component_register(SRCS "main.c" "telemetry.c"
                       PRIV_REQUIRES esp_driver_gpio esp_driver_spi esp_timer
                                     esp_wifi esp_event esp_netif nvs_flash mqtt)

set(POWERLIMIT_CERT_DIR "${CMAKE_CURRENT_LIST_DIR}/certs" CACHE PATH "Local mTLS certificate directory")
set(cert_dir "${POWERLIMIT_CERT_DIR}")
file(GLOB certificate_files CONFIGURE_DEPENDS "${cert_dir}/ca.crt" "${cert_dir}/cert.pem" "${cert_dir}/key.pem")
list(LENGTH certificate_files certificate_count)
if(certificate_count EQUAL 3)
    target_add_binary_data(${COMPONENT_LIB} "${cert_dir}/ca.crt" TEXT)
    target_add_binary_data(${COMPONENT_LIB} "${cert_dir}/cert.pem" TEXT)
    target_add_binary_data(${COMPONENT_LIB} "${cert_dir}/key.pem" TEXT)
    target_compile_definitions(${COMPONENT_LIB} PRIVATE POWERLIMIT_HAS_CERTIFICATES=1)
elseif(certificate_count GREATER 0)
    message(WARNING "Incomplete PowerLimit certificate set: MQTT disabled until all three files are present")
endif()
