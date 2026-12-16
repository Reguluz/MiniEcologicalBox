"""Run the PICO terrain compute shaders without a surface, window or renderer.

Requires Python 3.9+ and vulkan==1.3.275.1. Input DIR contains SPIR-V modules
and a 144-byte std140 SEED.params file per seed. Output SEED.bin is R16F.
--sandbox bakes the PC's authored basin and its outer hills into a separate R16F atlas.
--starters packs the selected random worlds after their full 48-step erosion pass.
"""
import argparse
import struct
from contextlib import ExitStack
from pathlib import Path

import vulkan as vk

ATLAS = 736
STARTER_SIZE = 512  # 500 cells at 1 km, plus the cubic filter and a margin.
SIZE = 704
STEPS = 48
GRID = 512  # DefaultDioramaConfig.tres, 256 m basin at 0.5 m per hydraulic cell
PARAMS = 144
COMPUTE = vk.VK_PIPELINE_STAGE_COMPUTE_SHADER_BIT
SHADER = vk.VK_SHADER_STAGE_COMPUTE_BIT
GENERAL = vk.VK_IMAGE_LAYOUT_GENERAL
SUBRESOURCE = vk.VkImageSubresourceRange(
    aspectMask=vk.VK_IMAGE_ASPECT_COLOR_BIT, levelCount=1, layerCount=1)


def solve(directory, seeds, wide, stack, sandbox=None):
    app = vk.VkApplicationInfo(pApplicationName="PICO watershed", apiVersion=vk.VK_MAKE_VERSION(1, 1, 0))
    instance = vk.vkCreateInstance(vk.VkInstanceCreateInfo(pApplicationInfo=app), None)
    stack.callback(vk.vkDestroyInstance, instance, None)
    for gpu in vk.vkEnumeratePhysicalDevices(instance):
        queues = vk.vkGetPhysicalDeviceQueueFamilyProperties(gpu)
        family = next((i for i, q in enumerate(queues) if q.queueFlags & vk.VK_QUEUE_COMPUTE_BIT), None)
        if family is not None:
            break
    else:
        raise RuntimeError("No Vulkan compute queue")
    features = vk.vkGetPhysicalDeviceFeatures(gpu)
    fmt = vk.vkGetPhysicalDeviceFormatProperties(gpu, vk.VK_FORMAT_R16_SFLOAT)
    wide = wide or not features.shaderStorageImageExtendedFormats or not (
        fmt.optimalTilingFeatures & vk.VK_FORMAT_FEATURE_STORAGE_IMAGE_BIT)
    print(vk.vkGetPhysicalDeviceProperties(gpu).deviceName, "R32F" if wide else "R16F", flush=True)
    qinfo = vk.VkDeviceQueueCreateInfo(queueFamilyIndex=family, queueCount=1, pQueuePriorities=[0.25])
    required = vk.VkPhysicalDeviceFeatures(shaderStorageImageExtendedFormats=int(not wide))
    device = vk.vkCreateDevice(gpu, vk.VkDeviceCreateInfo(pQueueCreateInfos=[qinfo],
                              pEnabledFeatures=required), None)
    stack.callback(vk.vkDestroyDevice, device, None)
    queue = vk.vkGetDeviceQueue(device, family, 0)
    mem = vk.vkGetPhysicalDeviceMemoryProperties(gpu)

    def own(kind, info):
        obj = getattr(vk, "vkCreate" + kind)(device, info, None)
        stack.callback(getattr(vk, "vkDestroy" + kind), device, obj, None)
        return obj

    def resource(kind, info, flags):
        obj = getattr(vk, "vkCreate" + kind)(device, info, None)
        req = getattr(vk, "vkGet" + kind + "MemoryRequirements")(device, obj)
        index = next(i for i in range(mem.memoryTypeCount)
                     if req.memoryTypeBits & (1 << i) and mem.memoryTypes[i].propertyFlags & flags == flags)
        alloc = vk.VkMemoryAllocateInfo(allocationSize=req.size, memoryTypeIndex=index)
        memory = vk.vkAllocateMemory(device, alloc, None)
        stack.callback(vk.vkFreeMemory, device, memory, None)
        stack.callback(getattr(vk, "vkDestroy" + kind), device, obj, None)
        getattr(vk, "vkBind" + kind + "Memory")(device, obj, memory, 0)
        return obj, memory

    def buffer(size, usage):
        info = vk.VkBufferCreateInfo(size=size, usage=usage)
        buf, memory = resource("Buffer", info, vk.VK_MEMORY_PROPERTY_HOST_VISIBLE_BIT |
                               vk.VK_MEMORY_PROPERTY_HOST_COHERENT_BIT)
        data = vk.vkMapMemory(device, memory, 0, size, 0)
        stack.callback(vk.vkUnmapMemory, device, memory)
        return buf, data

    def image(size, format_id, usage=0):
        info = vk.VkImageCreateInfo(imageType=vk.VK_IMAGE_TYPE_2D, format=format_id,
            extent=vk.VkExtent3D(width=size, height=size, depth=1), mipLevels=1, arrayLayers=1,
            samples=vk.VK_SAMPLE_COUNT_1_BIT, usage=vk.VK_IMAGE_USAGE_STORAGE_BIT | usage)
        obj, _ = resource("Image", info, vk.VK_MEMORY_PROPERTY_DEVICE_LOCAL_BIT)
        view = own("ImageView", vk.VkImageViewCreateInfo(image=obj, format=format_id,
                   viewType=vk.VK_IMAGE_VIEW_TYPE_2D, subresourceRange=SUBRESOURCE))
        return obj, view

    params, upload = buffer(PARAMS, vk.VK_BUFFER_USAGE_UNIFORM_BUFFER_BIT)
    output, download = buffer(ATLAS * ATLAS * (4 if wide else 2), vk.VK_BUFFER_USAGE_TRANSFER_DST_BIT)
    master = image(ATLAS, vk.VK_FORMAT_R32_SFLOAT if wide else vk.VK_FORMAT_R16_SFLOAT,
                   vk.VK_IMAGE_USAGE_TRANSFER_SRC_BIT)
    images = [master] + [image(SIZE, vk.VK_FORMAT_R32G32B32A32_SFLOAT) for _ in range(2)]
    ub = vk.VK_DESCRIPTOR_TYPE_UNIFORM_BUFFER
    storage = vk.VK_DESCRIPTOR_TYPE_STORAGE_IMAGE
    bindings = [vk.VkDescriptorSetLayoutBinding(binding=i, descriptorType=kind,
                descriptorCount=1, stageFlags=SHADER) for i, kind in enumerate([ub] + [storage] * 3)]
    bind_layout = own("DescriptorSetLayout", vk.VkDescriptorSetLayoutCreateInfo(pBindings=bindings))
    pool = own("DescriptorPool", vk.VkDescriptorPoolCreateInfo(maxSets=1, pPoolSizes=[
        vk.VkDescriptorPoolSize(type=ub, descriptorCount=1),
        vk.VkDescriptorPoolSize(type=storage, descriptorCount=3)]))
    descriptor = vk.vkAllocateDescriptorSets(device, vk.VkDescriptorSetAllocateInfo(
        descriptorPool=pool, pSetLayouts=[bind_layout]))[0]
    writes = [vk.VkWriteDescriptorSet(dstSet=descriptor, dstBinding=0, descriptorType=ub,
              pBufferInfo=[vk.VkDescriptorBufferInfo(buffer=params, range=PARAMS)])]
    for index, (_, view) in enumerate(images, 1):
        writes.append(vk.VkWriteDescriptorSet(dstSet=descriptor, dstBinding=index, descriptorType=storage,
                      pImageInfo=[vk.VkDescriptorImageInfo(imageView=view, imageLayout=GENERAL)]))
    vk.vkUpdateDescriptorSets(device, len(writes), writes, 0, None)
    layout = own("PipelineLayout", vk.VkPipelineLayoutCreateInfo(pSetLayouts=[bind_layout],
                 pPushConstantRanges=[vk.VkPushConstantRange(stageFlags=SHADER, size=4)]))

    def pipeline(key):
        blob = (directory / (key + ("_wide" if wide else "") + ".spv")).read_bytes()
        module = own("ShaderModule", vk.VkShaderModuleCreateInfo(codeSize=len(blob), pCode=blob))
        stage = vk.VkPipelineShaderStageCreateInfo(stage=SHADER, module=module, pName="main")
        info = vk.VkComputePipelineCreateInfo(stage=stage, layout=layout)
        obj = vk.vkCreateComputePipelines(device, None, 1, [info], None)[0]
        stack.callback(vk.vkDestroyPipeline, device, obj, None)
        return obj

    commands = own("CommandPool", vk.VkCommandPoolCreateInfo(queueFamilyIndex=family))
    read_write = vk.VK_ACCESS_SHADER_READ_BIT | vk.VK_ACCESS_SHADER_WRITE_BIT
    transitions = [vk.VkImageMemoryBarrier(image=obj, oldLayout=vk.VK_IMAGE_LAYOUT_UNDEFINED,
                   newLayout=GENERAL, dstAccessMask=read_write, subresourceRange=SUBRESOURCE,
                   srcQueueFamilyIndex=vk.VK_QUEUE_FAMILY_IGNORED, dstQueueFamilyIndex=vk.VK_QUEUE_FAMILY_IGNORED)
                   for obj, _ in images]
    point = vk.VK_PIPELINE_BIND_POINT_COMPUTE

    def begin():
        cmd = vk.vkAllocateCommandBuffers(device, vk.VkCommandBufferAllocateInfo(
            commandPool=commands, level=vk.VK_COMMAND_BUFFER_LEVEL_PRIMARY, commandBufferCount=1))[0]
        vk.vkBeginCommandBuffer(cmd, vk.VkCommandBufferBeginInfo())
        vk.vkCmdPipelineBarrier(cmd, vk.VK_PIPELINE_STAGE_TOP_OF_PIPE_BIT, COMPUTE, 0,
                                0, None, 0, None, len(transitions), transitions)
        vk.vkCmdBindDescriptorSets(cmd, point, layout, 0, 1, [descriptor], 0, None)
        return cmd

    def barrier(cmd, src, dst, src_access, dst_access):
        dependency = vk.VkMemoryBarrier(srcAccessMask=src_access, dstAccessMask=dst_access)
        vk.vkCmdPipelineBarrier(cmd, src, dst, 0, 1, [dependency], 0, None, 0, None)

    def finish(cmd):
        barrier(cmd, COMPUTE, vk.VK_PIPELINE_STAGE_TRANSFER_BIT,
                vk.VK_ACCESS_SHADER_WRITE_BIT, vk.VK_ACCESS_TRANSFER_READ_BIT)
        region = vk.VkBufferImageCopy(imageSubresource=vk.VkImageSubresourceLayers(
            aspectMask=vk.VK_IMAGE_ASPECT_COLOR_BIT, layerCount=1),
            imageExtent=vk.VkExtent3D(width=ATLAS, height=ATLAS, depth=1))
        vk.vkCmdCopyImageToBuffer(cmd, master[0], GENERAL, output, 1, [region])
        barrier(cmd, vk.VK_PIPELINE_STAGE_TRANSFER_BIT, vk.VK_PIPELINE_STAGE_HOST_BIT,
                vk.VK_ACCESS_TRANSFER_WRITE_BIT, vk.VK_ACCESS_HOST_READ_BIT)
        vk.vkEndCommandBuffer(cmd)
        return vk.VkSubmitInfo(pCommandBuffers=[cmd])

    def bake(submit, raw, destination):
        upload[:] = raw
        vk.vkQueueSubmit(queue, 1, [submit], None)
        vk.vkQueueWaitIdle(queue)
        heights = download[:]
        if wide:
            heights = struct.pack(f"<{ATLAS * ATLAS}e", *struct.unpack(f"<{ATLAS * ATLAS}f", heights))
        destination.write_bytes(heights)
        print(destination.stem, struct.unpack_from("<e", heights, (ATLAS + 1) * ATLAS)[0], flush=True)

    if sandbox is not None:
        # Preset 4 runs Init -> Master, without the random-world erosion pass.
        # The existing RGBA32F scratch image is large enough for the 512² basin.
        if GRID > SIZE:
            raise ValueError("Authored basin no longer fits in the scratch image")
        cmd = begin()
        vk.vkCmdBindPipeline(cmd, point, pipeline("sandbox_init"))
        vk.vkCmdDispatch(cmd, GRID // 16, GRID // 8, 1)
        barrier(cmd, COMPUTE, COMPUTE, vk.VK_ACCESS_SHADER_WRITE_BIT, read_write)
        vk.vkCmdBindPipeline(cmd, point, pipeline("sandbox_master"))
        vk.vkCmdDispatch(cmd, ATLAS // 16, ATLAS // 8, 1)
        raw = bytearray(PARAMS)
        struct.pack_into("<iiii", raw, 0, GRID, 64, 1, 0)
        struct.pack_into("<ff", raw, 24, 256.0, 0.0)
        struct.pack_into("<ii", raw, 128, 4, 0)
        bake(finish(cmd), raw, sandbox)

    cmd = begin()
    vk.vkCmdBindPipeline(cmd, point, pipeline("master"))
    vk.vkCmdDispatch(cmd, ATLAS // 16, ATLAS // 8, 1)
    vk.vkCmdBindPipeline(cmd, point, pipeline("watershed"))
    for phase in [0] + [1, 2] * STEPS + [3]:
        barrier(cmd, COMPUTE, COMPUTE, vk.VK_ACCESS_SHADER_WRITE_BIT, read_write)
        vk.vkCmdPushConstants(cmd, layout, SHADER, 0, 4, vk.ffi.new("uint32_t *", phase))
        vk.vkCmdDispatch(cmd, SIZE // 16, SIZE // 8, 1)
    submit = finish(cmd)
    for seed in seeds:
        raw = (directory / f"{seed}.params").read_bytes()
        if len(raw) != PARAMS or struct.unpack_from("<ii", raw, 128) != (7, seed):
            raise ValueError(f"Invalid parameters for seed {seed}")
        bake(submit, raw, directory / f"{seed}.bin")


def pack_starters(directory, seeds, destination):
    """Write records of a little-endian seed followed by the central R16F tile."""
    order = [int(value) for value in (directory / "starters.txt").read_text().splitlines()]
    if len(order) != 16 or len(set(order)) != len(order):
        raise ValueError("Expected 16 distinct PICO starters")
    crop = (ATLAS - STARTER_SIZE) // 2
    with destination.open("wb") as bank:
        for slot, seed in enumerate(order):
            if seed not in seeds or not 100000 <= seed <= 999999 or seed % 8 != slot % 8:
                raise ValueError(f"Missing or misplaced PICO starter {seed}")
            raw = (directory / f"{seed}.bin").read_bytes()
            if len(raw) != ATLAS * ATLAS * 2:
                raise ValueError(f"Invalid PICO starter atlas {seed}")
            bank.write(struct.pack("<I", seed))
            for row in range(crop, crop + STARTER_SIZE):
                offset = (row * ATLAS + crop) * 2
                bank.write(raw[offset:offset + STARTER_SIZE * 2])


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("directory", type=Path)
    parser.add_argument("seeds", nargs="*", type=int)
    parser.add_argument("--wide", action="store_true")
    parser.add_argument("--sandbox", type=Path)
    parser.add_argument("--starters", type=Path)
    args = parser.parse_args()
    targets = args.seeds or sorted(int(p.stem) for p in args.directory.glob("*.params"))
    if not targets:
        parser.error("No .params files")
    with ExitStack() as resources:
        solve(args.directory, targets, args.wide, resources, args.sandbox)
    if args.starters:
        pack_starters(args.directory, targets, args.starters)
