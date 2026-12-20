using System.ComponentModel.DataAnnotations;
namespace QuanLySanBai.ViewModels;
public class SportForm
{
    public int Id { get; set; }
    [Required(ErrorMessage = "Vui lòng nhập mã môn thể thao."), StringLength(50, ErrorMessage = "Mã môn thể thao tối đa 50 ký tự.")] public string Code { get; set; }="";
    [Required(ErrorMessage = "Vui lòng nhập tên môn thể thao."), StringLength(100, ErrorMessage = "Tên môn thể thao tối đa 100 ký tự.")] public string Name { get; set; }="";
    public bool Active { get; set; }=true;
}
public class CourtTypeForm
{
    public int Id { get; set; }
    [Range(1, int.MaxValue, ErrorMessage = "Vui lòng chọn môn thể thao.")] public int SportId { get; set; }
    [Required(ErrorMessage = "Vui lòng nhập tên loại sân."), StringLength(100, ErrorMessage = "Tên loại sân tối đa 100 ký tự.")] public string Name { get; set; }="";
    [Range(1, 1000, ErrorMessage = "Sức chứa phải từ 1 đến 1000.")] public int Capacity { get; set; }=10;
}
