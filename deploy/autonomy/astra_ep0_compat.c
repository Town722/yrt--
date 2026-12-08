#define _GNU_SOURCE
#include <dlfcn.h>
#include <stdint.h>
#include <stdio.h>

typedef int (*transfer_fn)(void *, uint8_t, uint8_t, uint16_t, uint16_t,
                           unsigned char *, uint16_t, unsigned int);

static transfer_fn transfer;
static void *(*device_for_handle)(void *);
static int (*describe_device)(void *, void *);

__attribute__((constructor))
static void load_libusb(void)
{
    void *lib = dlopen("libusb-1.0.so.0", RTLD_NOW | RTLD_LOCAL);
    if (lib) {
        transfer = (transfer_fn)dlsym(lib, "libusb_control_transfer");
        device_for_handle = dlsym(lib, "libusb_get_device");
        describe_device = dlsym(lib, "libusb_get_device_descriptor");
    }
    if (transfer && device_for_handle && describe_device)
        fputs("astra_ep0: libusb entry points resolved\n", stderr);
    else
        fputs("astra_ep0: failed to resolve libusb entry points\n", stderr);
}

int libusb_control_transfer(void *handle, uint8_t type, uint8_t request,
                            uint16_t value, uint16_t index, unsigned char *data,
                            uint16_t length, unsigned int timeout)
{
    if (!transfer)
        return -99;

    if (type == 0x80 && request == 0x06 && value == 0x0300 &&
        index == 0x0409 && length == 1) {
        unsigned char descriptor[18];
        if (device_for_handle && describe_device &&
            describe_device(device_for_handle(handle), descriptor) == 0 &&
            descriptor[8] == 0xc5 && descriptor[9] == 0x2b &&
            descriptor[10] == 0x03 && descriptor[11] == 0x04) {
            fputs("astra_ep0: skipped one-byte language descriptor request\n", stderr);
            return -9;
        }
    }

    return transfer(handle, type, request, value, index, data, length, timeout);
}
